# Thermals and cooling (issue 60)

Authority for the THERM requirements. Owner direction (2026-12-14, issue 60): taskbar-thermals is
replaced completely, like the StartAllBack replacement, and THRM is integrated completely: "The end
goal of Pathweft is to make like PowerToys, to have a single manager instead of 20 different
unoptimized tools each one with their own polling and resource requirements." One sensor reader
feeds the taskbar readout, the CPU/GPU pages, the history and (stage TH2) the cooler's curve.

Stages: **TH1 (S194)** the hardware service with the shared sensor reader, and the taskbar-thermals
replacement. **TH2** the cooling service (THRM's device side ported into the hardware service),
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

`reading`: `cpu_temp`, `cpu_load`, `cpu_power`, `cpu_clock` (MHz, fastest core), `soc_voltage`,
`core_voltage`, `gpu_temp`, `gpu_hotspot`, `gpu_load`, `gpu_power`, `gpu_mem_clock` (MHz),
`gpu_mem_temp`, `ram_used` (bytes), `ram_total` (bytes), `net_down`, `net_up`, `disk_read`,
`disk_write` (bytes/s), `fans` `[{name, rpm}]`.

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
| THERM-10 | The Performance strip gains a Thermals widget (CPU temperature, GPU temperature, last minute's CPU temperature line) that opens the Thermals page: temperature and power graphs over the shared time windows (MONITOR-46) from the service's history, value chips (clocks, voltages, fans, maximums), the spike table and the stability events with Mark as seen; the CPU and GPU cards show their temperature in their subtitles. Accepted with a fake hardware pipe: the widget shows the fixture temperatures, the page graphs the fixture history and lists the fixture spikes and events. |
| THERM-11 | Settings, Thermals: readout on/off, metrics, font size, thresholds, alerts, spike jump and hot level (sent to the service with `configure`), stability alerts. Settings, Services lists the hardware service's state, uptime, samples, CPU temperature availability (PawnIO) and memory. Accepted on a test profile. |
| THERM-12 | MCP `get_thermals`: current reading, maximums, the history of a metric over a window, spikes and stability events. Read only. Accepted against the fake pipe. |
| THERM-13 | Help, What's new and the release notes describe the readout, the Thermals page and the service; the taskbar-thermals parity checklist in issue 60 is ticked in the release record. |

## Parity checklist (taskbar-thermals 1.2.4), ticked in 1.1.223 (docs/verification/2026-12-14-s194-release.md)

Overlay metrics and colour thresholds (THERM-05), drag position (05), click-to-panel (06),
right-click menu (06), 10 min / 1 h / 24 h charts → the shared windows 5 min..12 months (06, 10),
spike CSV (04), WHEA / blue screen / unexpected shutdown notices with Mark as seen (07, 08), start
with Windows without a UAC prompt (06; the service needs none), StartAllBack surface (05),
cooler RPM from THRM (09), full-screen hiding (05), dark and light theme (05), per-monitor DPI
(05), sensor dump (01 `dump`). Turkish UI and the GitHub update check are not carried: Pathweft is
English and has its own updater.
