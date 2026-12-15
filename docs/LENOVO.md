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

## Parity checklist

Ticked as the stages land. Done: the laptop's CPU and GPU fan speeds and their top speed on the Thermals page
(THERM-23, 1.1.230); the laptop fans following the cooler (THERM-24, 1.1.232).
