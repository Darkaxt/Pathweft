# Thermals and cooling (issue 60)

Authority for the THERM requirements. Owner direction (2026-12-14, issue 60): taskbar-thermals is
replaced completely, like the StartAllBack replacement, and THRM is integrated completely: "The end
goal of Pathweft is to make like PowerToys, to have a single manager instead of 20 different
unoptimized tools each one with their own polling and resource requirements." One sensor reader
feeds the taskbar readout, the CPU/GPU pages, the history and (stage TH2) the cooler's curve.

Stages: **TH1 (S194)** the hardware service with the shared sensor reader, and the taskbar-thermals
replacement. **TH2a (S197)** and **TH2b** the cooling service (THRM's device side ported into the hardware service),
the Cooling page and the cooler MCP tools. Firmware flashing and microphone noise calibration are
later TH2 items; THRM's RTSS overlay is dropped unless the owner asks.

## Architecture

- **Hardware service** (`native/pathweft-hardware`, C# .NET 10, framework-dependent like
  Pathweft.exe): Windows service `PathweftHardware` ("Pathweft hardware service"), LocalSystem,
  automatic start, installed from `{app}\services\hardware\pathweft-hardwared.exe` by the
  installer like the network and index services (CORE-42). It reads the sensors once a second
  with LibreHardwareMonitorLib 0.9.6 (MPL-2.0; CPU and board sensors through the PawnIO driver
  when it is installed) plus the Windows counters for CPU utility, RAM, network and disk. It keeps
  the history, detects temperature spikes and writes the spike log. Running as a service it needs
  no UAC prompt at sign-in and keeps sampling while Pathweft's window is closed. TH2 adds the
  cooler to this process so the curve reads the same sensors.
- **Data**: `%ProgramData%\Pathweft\services\hardware` (SYSTEM and Administrators full control,
  Users read): `history-10s.bin`, `history-60s.bin`, `history-3600s.bin`, `spikes.csv`,
  `config.json`, `service.log` (capped at 1 MiB, one previous copy).
- **Pipe** `Pathweft.Hardware.v1`: SYSTEM and Administrators full control, Authenticated Users
  read/write. Protocol below.
- **Pathweft helper** (Agent.cs, the sign-in helper that already hosts Win+E and the Start
  menu) hosts the taskbar readout, its menu, the alerts and the stability watcher.
- **Pathweft window**: a Thermals widget in the Performance strip opens the Thermals page;
  Settings has a Thermals section; Settings, Services lists the hardware service; the MCP gains
  `get_thermals`.

## Pipe protocol (v1)

One JSON object per line each way on a kept connection; requests take turns, as the network
service's pipe (NET-07). Every request carries `"v":1` and `"op"`. Every answer has `"ok"`; a
refusal is `{"ok":false,"error":"text"}`. Times are UTC ISO-8601 strings with offset; series times
are Unix milliseconds. Absent readings are `null`, never 0 (LibreHardwareMonitor reports 0 for a
sensor it cannot read without the driver; such values are `null`).

| op | request fields | answer fields |
|---|---|---|
| `health` | – | `version`, `started`, `uptime_s`, `samples`, `errors`, `last_sample`, `cpu_name`, `gpu_name`, `pawnio` (bool: CPU temperature is readable), `data_bytes` |
| `snapshot` | – | `t`, `reading` (below), `max` `{cpu_temp, gpu_temp, since}`, `last_spike` (spike row or null), `stale` (bool: last sample older than 3 s) |
| `history` | `metric`, `from`, `to` (ISO) | `step_s`, `points`: `[[t_ms, avg, max], ...]` oldest first, gaps omitted |
| `sensors` | – | `hardware`: `[{name, type, sensors:[{type, name, value, min, max}], sub:[...]}]` |
| `spikes` | `limit` (1..1000, default 200) | `rows`: spike rows newest first |
| `configure` | `spike_jump` (3..40 °C), `spike_hot` (50..110 °C) | `spike_jump`, `spike_hot` |
| `reset_max` | – | `max` |
| `cooler_status` | – | `enabled`, `state` (`off`, `connected`, `no_device`, `thrm_running`, `suspended`), `error`, `thrm_running`, `model`, `firmware`, `tier`, `current_rpm`, `target_rpm`, `realtime`, `gear`, `control_temp` (the smoothed curve temperature), `commanded_rpm`, `light_band`, `gear_table`, `laptop` (THERM-24: `supported`, `state` `off`, `following`, `needs_custom`, `unsupported` or `error`, `level`, `power_mode`, `other_writer`, `error`; absent on a machine without the Lenovo fan interface while off), `config` (below) |
| `cooler_set` | any of `enabled`, `mode` (`curve`, `gear`, `fixed`), `gear`, `level`, `rpm`, `profile`, `temp_source`, `lights`, `brightness`, `light_speed`, `colours`, `bands`, `gear_rpm`, `gear_light`, `power_on_start`, `smart_start_stop`, `suspend_turn_off`, `laptop_follow` (refused without the Lenovo fan interface) | `outcome` (`applied` or `saved`), `config` |
| `cooler_curve` | `profile`, `name`, `points` (`[[temp_c, rpm], ...]`), `activate`, `delete` | `outcome`, `profile` (the curve's id), `config` |
| `cooler_import` | `text` (THRM's config.json, read by Pathweft from the signed-in user's profile) | `outcome`, `config` |

`reading`: `cpu_temp`, `cpu_load`, `cpu_power`, `cpu_clock` (MHz, fastest core), `soc_voltage`,
`core_voltage`, `gpu_temp`, `gpu_hotspot`, `gpu_load`, `gpu_power`, `gpu_mem_clock` (MHz),
`gpu_mem_temp`, `ram_used` (bytes), `ram_total` (bytes), `net_down`, `net_up`, `disk_read`,
`disk_write` (bytes/s), `fans` `[{name, rpm, max}]` (`max` the fan's top speed when known; on Lenovo laptops the CPU and GPU fans come from the
firmware's WMI interface, read only, every 2 s), `parts` `[{kind, name, temp, bus}]` (THERM-23: kind
`cpu_core`, `memory`, `storage` or `board`; drives are read every 30 s; `bus` is `usb` for a drive Windows reports on USB,
else absent, and a drive LibreHardwareMonitor leaves unnamed takes Windows' vendor and product name). The snapshot adds `cooler`
`{model, current_rpm, target_rpm, mode}` while Pathweft controls a connected cooler, else null.

Cooler `config` (`cooler.json` in the data folder): `enabled` (default false), `mode`,
`active_profile`, `profiles` `[{id, name, points, offsets}]`, `gear`, `gear_levels`, `gear_rpm`
(4 gears × low/medium/high), `fixed_rpm`, `temp_source` (`max`, `cpu`, `gpu`), `lights` (`off`,
`smart_temp`, `single`, `multi`, `rotation`, `flow`, `breathing`), `light_speed`, `brightness`,
`colours`, `bands` (smart-temperature presets), `gear_light`, `power_on_start`,
`smart_start_stop` (`off`, `immediate`, `delayed`), `suspend_turn_off`, `laptop_follow`, `imported`, and THRM's
tuning (learning, bias, target temperature, ramp limits, spike filter). A refusal (THRM running, a
gear the controller cannot select, an invalid curve) is the usual `{"ok":false,"error"}` and
changes nothing. Console mode never opens a real cooler: `--cooler-fake <log>` emulates a BS2 Pro
and writes every frame to the log; `--thrm-pipe <name>` stands in for THRM's process.

History metrics: `cpu_temp`, `cpu_load`, `cpu_power`, `gpu_temp`, `gpu_load`, `gpu_power`,
`gpu_mem_temp`. The service picks the tier by the range: up to 20 minutes the 1-second memory
ring (last 20 minutes), up to 2 days 10-second rows (kept 48 hours), up to 31 days 1-minute rows
(kept 31 days), longer 1-hour rows (kept 400 days). Each row stores average and maximum.

Spike row: `t`, `reason` (`jump` or `hot`), `before`, `temp`, `cpu_load`, `gpu_temp`,
`gpu_load`, `top` `[{name, percent}]` (the five busiest processes over the last second, by CPU).
A spike is a CPU temperature rise of `spike_jump` (default 10 °C) within 5 s, or a reading at or
above `spike_hot` (default 85 °C), at most one per 30 s. `spikes.csv` keeps taskbar-thermals'
columns: `Time,Reason,CPU °C before,CPU °C,CPU %,GPU °C,GPU %,Top CPU processes` (UTF-8 with BOM,
local time `yyyy-MM-dd HH:mm:ss`, reason `jump +N°C` or `high temperature`, processes
`name N%; ...`).

Service commands (elevated): `install` (create or update and start), `uninstall`, `start`,
`stop`, `status`, `dump <file>` (every sensor and 20 one-second CPU lines, like taskbar-thermals'
`--dump`). `run --console --pipe <name> --data <dir>` runs the same loop without the service
manager for verification.

## Requirements (TH1, S194)

| ID | Requirement and acceptance |
|---|---|
| THERM-01 | The hardware service above is built from `native/pathweft-hardware`, shipped in `services\hardware`, installed, updated and removed by the installer like the network service, and answers the v1 protocol. Accepted when the package holds the service and its third-party licence notice, the installer stops it before replacing it and installs it after, and the console mode answers `health`, `snapshot`, `history`, `sensors`, `spikes`, `configure` and `reset_max` on a test pipe with a test data folder. |
| THERM-02 | One sensor reader: CPU temperature (Tctl/Tdie, else package, else the hottest named core sensor), CPU utility (the counter Task Manager shows), package power, fastest core clock, SoC and core voltage, GPU core temperature, hotspot and memory-junction temperature, load, power and memory clock, RAM, network (physical adapters) and disk rates, and board fan speeds, once a second. Unreadable values are null. Accepted when the console mode reports these fields and the hardware service is the only Pathweft component that opens LibreHardwareMonitor. |
| THERM-03 | History in four tiers (1 s for 20 minutes, 10 s for 48 hours, 1 minute for 31 days, 1 hour for 400 days) with average and maximum, surviving service restarts. Accepted when a restarted console instance answers the history it wrote before. |
| THERM-04 | Spike log as above, `spikes.csv` with taskbar-thermals' columns, the last spike in `snapshot`. Accepted with a fixture reading sequence that rises 12 °C within 5 s. |
| THERM-05 | The taskbar readout (Settings, Thermals; off by default) in the Pathweft helper: a borderless per-pixel-alpha strip above the taskbar left of the notification area, the metrics chosen in Settings (CPU and GPU temperature, usage, power and clock; GPU memory temperature; RAM usage and used; network down and up; disk read and write; cooler fan speed), CPU and GPU temperatures in the warn and hot colours past their thresholds (defaults CPU 75/85, GPU 75/83), drag to move along the taskbar (position kept), hidden over full-screen apps and an auto-hidden taskbar, the StartAllBack separated tray surface matched, `--` and a stale tooltip when the service's sample is older than 3 intervals. Accepted when the readout renders every metric with fixture readings in both themes and at 100, 150 and 200 % scale, places itself left of the tray, keeps a dragged position, and colours a fixture CPU 80 °C as warn and 90 °C as hot. Revised 2026-12-14 (owner: the readout covered the LLM Coordinator status strip): not dragged, it steps left of small always-on-top strips other programs keep on the taskbar. |
| THERM-06 | Click on the readout opens the Thermals panel (current values, the shared time windows over the service's history, voltages, fans, maximum temperatures). Right-click: maximum CPU/GPU temperature, last spike, new stability events, Details, Task Manager, Spike log, Settings, Reset maximum, Reset position, Start with Windows (the helper's sign-in entry, no UAC prompt), Turn off the readout. Accepted when the menu lists these items with fixture data and each opens or does its action. |
| THERM-07 | Alerts from the helper's tray icon: CPU or GPU above its alert temperature (defaults 88 and 85 °C) for its alert time (default 10 s), once until it falls back; stability events. Accepted with fixture readings and fixture events. |
| THERM-08 | Stability watcher: WHEA-Logger errors and warnings (ID 17 listed but not alarming), Kernel-Power 41 and blue screens (WER-SystemErrorReporting 1001) from the System log in the last 7 days, live, with "Mark as seen" storing the moment so later events belong to the new setting. Accepted with a fixture event list (the real System log is only read). |
| THERM-09 | Cooler fan speed from THRM's `THRM-IPC` pipe, read only (until TH2): BS2 Pro and BS3 Pro by product ID, RPM / 4,000 as a percentage, `--%` when unavailable. Accepted against a fake THRM pipe; Pathweft never sends a control request to THRM. |
| THERM-10 | The Performance strip gains a Thermals widget (CPU temperature, GPU temperature, last minute's CPU temperature line; both temperatures in its value since THERM-27) that opens the Thermals page: temperature and power graphs over the shared time windows (MONITOR-46) from the service's history, value chips (clocks, voltages, fans, maximums), the spike table and the stability events with Mark as seen; the CPU and GPU cards show their temperature in their subtitles. Accepted with a fake hardware pipe: the widget shows the fixture temperatures, the page graphs the fixture history and lists the fixture spikes and events. |
| THERM-11 | Settings, Thermals: readout on/off, metrics, font size, thresholds, alerts, spike jump and hot level (sent to the service with `configure`), stability alerts. Settings, Services lists the hardware service's state, uptime, samples, CPU temperature availability (PawnIO) and memory. Accepted on a test profile. |
| THERM-12 | MCP `get_thermals`: current reading, maximums, the history of a metric over a window, spikes and stability events. Read only. Accepted against the fake pipe. |
| THERM-13 | Help, What's new and the release notes describe the readout, the Thermals page and the service; the taskbar-thermals parity checklist in issue 60 is ticked in the release record. |

## Requirements (TH2a, S197)

THRM's device side (TIANLI0/THRM, MIT) is ported into the hardware service; the formulas and
command sequences follow THRM's source. Cooler control is off until the owner turns it on, and
Pathweft leaves the cooler alone while THRM runs, so the two never drive it at once.

THRM upstream reviewed through 655646ee7. A daily Reframe watch on THRM's main branch lists the newer commits worth
porting; update this line when a port ships.

| ID | Requirement and acceptance |
|---|---|
| THERM-14 | The service talks to a Flydigi BS2, BS2 Pro, BS3 or BS3 Pro over HID (VID 37D7) with THRM's frame format (25-byte reports, magic, length, checksum), one reader thread and a response broker, and answers `cooler_status`. Coolers on USB and on Bluetooth (HID over GATT) are both HID devices. When Windows refuses the service (THRM's Flydigi compatibility setting gives the cooler a DACL that denies LocalSystem and allows the signed-in user), the service opens it as the user signed in at the console and keeps the handle; S198, 1.1.227, after the owner's BS3 Pro on Bluetooth showed No cooler found. Accepted when the console mode with the fake cooler connects, reports the model and the speeds, and every frame in the log is well-formed; the console-user open by source inspection, since tests never open the real cooler. |
| THERM-15 | Connection life cycle as THRM: reconnect delays, startup replay (mode speed, gear light, smart start/stop, power-on start), sleep hands the cooler off (fan and lights off first when `suspend_turn_off`) and resume reconnects, turning control off hands the fan back to the remembered manual gear. Accepted with the fake cooler: the replay frames appear and turning off sends the gear selection and releases it. |
| THERM-16 | Curve control as THRM: EMA smoothing, the raw and smoothed spike filters, the learned offsets applied with their bias and cap, ramp limits, minimum change, the safe fallback after three unreadable temperatures; the snapshot carries the cooler so the readout's fan speed comes from Pathweft. Accepted with fixture readings at 90 °C and an imported curve: the fake cooler is set to 2,600 RPM and the readout reads it. |
| THERM-17 | Manual gears and levels (the tier limits), fixed speed, lights (off, smart temperature bands, one or three colours, rotation, flow, breathing; brightness and speed), gear light, power-on start, smart start/stop; refusals change nothing. Accepted with the fake cooler: a gear selects it, one colour uploads a light programme, a falling curve and enabling while THRM runs are refused. |
| THERM-18 | Import THRM settings: Pathweft reads THRM's config.json in the signed-in user's profile (read only) and the service takes the curves with their learned offsets, the active curve, mode, gears, levels and speeds, lights and device options; control stays as it is. Accepted with a fixture copy. |
| THERM-19 | The Thermals page has internal tabs as the Network page: Temperatures (graph and spikes), Components, Stability events (with the count of new events) and Cooling. Cooling (shown once the service answers `cooler_status`) has the state chips, the mode pill, the curve editor in the graph's style (drag, add, remove points; the live point; learned offsets dashed), the curve picker (hidden with one curve), the gear and level pills, the fixed speed, lights and device options, Import THRM settings, and the result as a chip. The page opens under the System analysis heading as the CPU page does (below the caption buttons, Back to files at the right) with the tabs in the middle of their own row below it (owner, 2026-12-15, S199); Import THRM settings sits at the right of the switch and mode row (S198). The curve chart labels every 1,000 RPM grid line and the light brightness shows its percent (S199). Accepted with the fake cooler. |
| THERM-20 | Settings, Thermals, Cooler: the switch (off by default; a refusal reverts it and shows the reason as a chip) and Import THRM settings. Accepted on a test profile. |
| THERM-21 | MCP `get_cooler` (read only), `set_cooler` and `set_cooler_curve`: each change opens Pathweft's review window with every setting before and after, changes nothing without Apply, and reads the cooler back (Confirmed, Not confirmed, Not applied, Nothing to change, Declined). Accepted with the review answered Apply under verification. |
| THERM-22 | Help, What's new and the release notes describe the cooler control, the tabs and the Components map; the THRM parity checklist below is updated in the release record. |
| THERM-23 | Components tab (owner, 2026-12-15: "a generic computer schema and use a head map over the components"): a generic PC drawn as a board with the CPU and a cell per core, the memory modules, the GPU with its memory, the drives, the fans and the cooler, each coloured by its temperature against its warm and hot limits (the CPU and GPU use the Thermals settings); parts without a temperature show their load or speed; hovering shows the values. Each drive row says on hover that its temperature is the drive's internal sensor (owner, 2026-12-15, about an external SSD at 90 °C that felt cool: "that has to be wrong I am touching it"), marks drives connected over USB, and a drive without a model name takes the name Windows gives it ("Drive" if neither has one); control, padding and replacement characters are removed from drive names first, so a USB bridge reporting only those shows Windows' name or "USB drive" (owner, 2026-12-15, a USB drive row with no name; S204, 1.1.233). The Fans section shows the cooler and the board's other fans, spread evenly and centred both ways in the section; a Lenovo laptop's own CPU and GPU fans (owner, 2026-12-15: "could we show in the graph the internal fans?") sit on the CPU and GPU blocks, clear of the cores and the GPU memory (owner, 2026-12-15: "Should we move the CPU & GEPU fans into the respective components in the graph?", S202, 1.1.231): the CPU fan centred in the CPU block when no cores are drawn (in the strip right of its name otherwise), the GPU fan in the free part of the GPU block left of the GPU memory, level with it, each with its speed under it (owner, 2026-12-15, S204, 1.1.233); every fan shows its speed and its percent of its top speed (the laptop fans' maximum from the firmware; the cooler's 4,000 RPM top gear); the cool-to-hot scale stays inside the board (owner: the legend "is overflowing the restricted board area"). S201, 1.1.230. A drawing of the owner's actual laptop is a later follow-up. Accepted with fixture parts. |
| THERM-24 | Laptop fans follow the cooler (owner, 2026-12-15: "I think this is worth implementing, but keeping optional, and probably we could make it proportional to the max speed (if BS3 Pro max is 4000 and the internal fans is 5000, 80% of 4000 should translate into 80% of 5000)"). An option, off by default, on the Cooling tab and in Settings, Thermals, Cooler, shown on Lenovo laptops (the hardware service finds LENOVO_FAN_METHOD); `set_cooler` takes it as `laptop_follow` through the review window. While Pathweft drives the cooler and the option is on, the cooler's commanded speed as a share of its top speed is applied to each laptop fan's maximum. The top is the ceiling the cooler reports in its status on its power now, as THRM reads it (frontend lib/manualGearPresets.ts getReportedMaxRpm: max-gear code 2, 3 or A 2,760 RPM, 4 or C 3,300, 6 or E 4,000; BS2 and BS3 3,300; an unmapped code the extreme gear slot; before any status 4,000), not the gear slots' current speeds (until S207 their largest, 3,700 RPM at the medium levels, so 3,600 RPM read as 97%); `cooler_status` and the snapshot's cooler line carry it as `top_rpm`, the readout's and Components' percent use it, and the Cooling tab shows Top 3,300 RPM (with the PD charger hint) below 4,000 (owner, 2026-12-15: "ok I must have said something wrong, a GPU at 56º is also at 100%" / "You know that the external fan has a few profiles and the max of 4000 only applies when directly plugged to the wall, right?"; S207, 1.1.236). On the fan curve each laptop fan follows its own chip: the table is one list of ten levels for both fans, and each fan reaches point i when its own sensor (SensorTable_Data: one fan's points are the CPU's, the other's the GPU's; points padded with 127 are not a chip's) reaches its temperature there, so each point gets the level nearest to the curve's speed (learned offsets included) at that point's temperature as a share of the top, the faster over the fans, never falling along the table; a cool GPU's fan then stays low while a hot CPU's runs fast (`laptop.per_chip`, `laptop.table`; the chip Laptop fans by chip, levels a–b). In fixed speed and gear modes, or without sensor points, the single level below applies at all points (LENOVO_FAN_TABLE_DATA, Custom mode rows), and the fan table gets the level (1..10) whose speed is nearest to that (the faster on a tie; the highest over the fans; until S205 the first level at or above it, which ran the fans at full speed whenever the cooler passed 86%, Lenovo's top two levels being 4,400 and 5,100 RPM: owner, 2026-12-15: "why are the internal at 100%" / "But the external fan reads at 83% to 90%" / "I told you that I want to keep the same intensitity percentage wise internally and externally"; the nearest of the firmware's ten levels is the closest share it can run; S205, 1.1.234), at all ten points, never below the firmware's minimum (1,1,1,1,1,1,1,1,3,5); written with Fan_Set_Table's 64-byte buffer (1, 0, a zero uint32, ten little-endian uint16 levels). A faster level is written at once, a slower one after 5 s. The table applies only in Custom mode: Pathweft never changes the power mode; outside Custom it writes nothing and says the laptop fans need Custom mode. When another program (Lenovo Legion Toolkit) rewrites the table, Pathweft writes its own again within 10 s (once a minute when the firmware does not read its table back), and a chip says the toolkit also sets the fans. The table found before the first write is written back when the option is turned off, cooler control stops or is released, THRM takes the cooler, the temperatures are lost (the safe fallback: the firmware's own curve takes over), before sleep and when the service stops (in Custom mode; otherwise once Custom returns). Accepted with the fake firmware (levels shaped like Lenovo's, 4,400 then 5,100 RPM at the top): off by default with nothing written; the fake cooler on the strong ceiling: top 3,300 RPM, 2,600 RPM 79%, level 9, the readout 79% and the Top chip, then 4,000 again; on the curve with CPU points 30..100 °C and a GPU at 30 °C the table 3,4,4,5,6,7,7,7,8,8 and the by-chip chip; 65% gives level 7 as the exact 64-byte buffer; 80% gives level 9; 90% stays on level 9; 97% gives level 10; 800 RPM gives level 1 with the minimum kept; Balance writes nothing and shows the chip; Custom again writes the table again; a foreign rewrite is undone; off restores the earlier table. S203, 1.1.232. |
| THERM-25 | Laptop fans when the cooler disconnects (owner, 2026-12-15: "I have enabled the "Laptop fans follow the cooler". Make sure that if the cooler disconnect, they don't just die."). While the laptop fans follow the cooler and the cooler is lost (a failed write, three failed speed writes, 20 read errors in a row, or it cannot be opened), the laptop's earlier fan table is written back at once, without the 3 s wait, so the laptop's own curve drives its fans; the Cooling tab shows the chip "Laptop fans on their own curve" and `cooler_status` `laptop.state` is `cooler_lost`. When the cooler returns the laptop fans follow it again once its speed is known; until then (just connected, no speed yet) the laptop keeps its own table (state `waiting`) instead of a level computed from an unknown speed. The earlier table is kept in the service's data folder (laptop-fans.json) while Pathweft's table is applied, so a service restart while following still restores the laptop's own table; a flat table that Pathweft itself wrote is never taken as the earlier one (Lenovo's default 1..10 is used instead). Accepted with the fake cooler unplugged: the laptop's earlier table returns, the chip shows, and after replugging the laptop fans follow again. S204, 1.1.233. |
| THERM-26 | Learning (owner, 2026-12-15: "Do we have the learning mode wired?" and earlier "we can decide after the updates if we should make the internal fans also target the same temperature and use the smart function to train then"). THRM's SmartControl learning, ported from THRM (MIT): when the curve's temperature is steady at a curve point (a window of samples within 2 °C and 120 RPM, after a settle delay; THRM's learnWindow, learnDelay and learnRate, imported), that point's offset moves toward the target temperature band (above the target: faster, below target minus the hysteresis: slower), by THRM's step (at most 80 RPM a time, capped at the maximum offset), using the point's measured cooling efficiency once its history spans enough speeds; then local smoothing, the bias (Balanced, Cooler: never slower, Quieter: never faster) and a non-decreasing effective curve. The learned offsets are saved with the curve every 3 minutes and at stop or sleep, only when the curve was not changed meanwhile; THRM's microphone noise profile is not ported. The Cooling tab's curve toolbar has "Learn from the temperatures" (off unless imported on), the bias pill and Forget learned; a chip says how many points are learned with the time of the last change; the chart shows the offsets only while learning is on. the service's `set_cooler` takes `learning`, `learning_bias` and `reset_learning`, and MCP `set_cooler` takes `learning` and `learning_bias` through the review window; `cooler_status` has `learned_at`. The laptop fans follow the cooler's learned speed through THERM-24. Accepted with the fake cooler: a steady 90 °C above a 72 °C target raises the 90 °C point by at most 80 RPM with the curve non-decreasing and the chips shown; Forget learned clears the offsets and the curve's own speed returns. S204, 1.1.233. |
| THERM-27 | The Thermals widget shows both temperatures (owner, 2026-12-15: "This widget should likely show the CPU and GPU temps since we have 3 fans"): its value is "CPU °C · GPU °C" (the GPU alone when the CPU has no reading), its subtitle names them (or says the CPU needs PawnIO, or that the reading is stale), and its colour is the worse of the CPU's and GPU's warm and hot levels; the line stays the CPU's last minute. Accepted with the fake hardware pipe: "90°C · 86°C" with "CPU · GPU". S204, 1.1.233. |

## THRM parity checklist

TH2a (S197): HID transport and frame format (14), connection, replay, sleep and hand-back (15),
curve control with EMA, spike filters, learned offsets, ramps and safe fallback (16), gears and
levels with tier limits, fixed speed, lights with all modes and bands, gear light, power-on start,
smart start/stop (17), settings import (18), the Cooling UI with the curve editor and curve
profiles (19), the Settings switch (20), MCP control (21).

TH2b: the laptop fans following the cooler (THERM-24, S203, 1.1.232; owner, 2026-12-15, after asking whether the laptop's own fans should aim at the same temperature and learn through the smart function), safe on cooler loss (THERM-25), and SmartControl learning (THERM-26), S204, 1.1.233. Later: time schedules
for curves, global hotkeys, curve share codes, Legion Fn+Q mapping, the BS1 over Bluetooth,
maintenance commands (initialize, clear latch, factory reset), noise calibration and the cooling
benefit report, firmware updates. THRM's RTSS overlay is dropped unless the owner asks.

## Parity checklist (taskbar-thermals 1.2.4), ticked in 1.1.223 (docs/verification/2026-12-14-s194-release.md)

Overlay metrics and colour thresholds (THERM-05), drag position (05), click-to-panel (06),
right-click menu (06), 10 min / 1 h / 24 h charts → the shared windows 5 min..12 months (06, 10),
spike CSV (04), WHEA / blue screen / unexpected shutdown notices with Mark as seen (07, 08), start
with Windows without a UAC prompt (06; the service needs none), StartAllBack surface (05),
cooler RPM from THRM (09), full-screen hiding (05), dark and light theme (05), per-monitor DPI
(05), sensor dump (01 `dump`). Turkish UI and the GitHub update check are not carried: Pathweft is
English and has its own updater.
