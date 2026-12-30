# Row-by-row parity list - Part C, continued: commands, state, settings and log

Compared again after the open rows were built. What each of them was settled by, and why some are left out, is in [AMBILIGHT-PARITY.md](../AMBILIGHT-PARITY.md), "Open rows". Rows C-1 to C-148 are in [day and keep awake](day-awake.md), with the names that are used here.

## 13. Control interface: connection

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
| --- | --- | --- | --- | --- | --- |
| C-149 | Local pipe with a random name for this user only; a private record with endpoint, token, pid, protocol 1 | OfficeControlServer.h:19-31 | Same, record `lights-control.json` (`pipe.rs`, `open`) | AMB-11 | **same**: other names |
| C-150 | One JSON object a line; answer `id`, `ok`, `result` or `error` | OfficeControlServer.h:44-59 | Same (`pipe.rs`) | AMB-11 | **same** |
| C-151 | A wrong token or more than 262144 bytes ends the connection | OfficeControlServer.h:43,49 | Same limit (`pipe.rs`, `MOST`) | AMB-11 | **same** |
| C-152 | The record is removed at the end, unless it is another copy's | OfficeControlServer.h:66-77 | Same (`pipe.rs`, `Drop`) | AMB-11 | **same** |
| C-153 | A test ends when the client that began it goes | OfficeControlServer.h:36-40,53 | A test ends when the connection that began it goes. A refused test is turned away before the owner of the running test changes, so the running one still ends with its own client. A page's numbered test ends 5 s after its last sign of life (control/trial.rs begin_test; control.rs client_gone) | AMB-29, AMB-40, AMB-50 | same |
| C-154 | Every command but `snapshot` is written to the log | OfficeAmbience.cpp:896 | Every command that changes something is written to the log as control_action; commands that only look are left out, as snapshot was (control.rs) | AMB-34 | same |

## 14. Control interface: commands

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
| --- | --- | --- | --- | --- | --- |
| C-155 | `snapshot` with `preview`, `preview_generation`, `preview_blur` 0 to 10 | OfficeAmbience.cpp:884-894 | Same (`control.rs`, `snapshot`) | AMB-11 | **same** |
| C-156 | `snapshot` with `hardware`: devices, profiles, detecting, percent | OfficeAmbience.cpp:893,1017-1021 | The snapshot always tells the lights with identity, details, LED count and whether they have effects, the profiles, detecting and percent. With OpenRGB the page also counts the lights that are not in the light map (control/network.rs lights_json; AmbientDevicesTab.cs) | AMB-44 | same |
| C-157 | `detection_status`: the text of what is being looked for now | OfficeAmbience.cpp:1020 | The own engine sends detection_status with the name of what is being looked for; it is readable under State, Details. OpenRGB still sends its own text in the hardware snapshot; the old panel did not show it either (control/profiles.rs rescan_status; control.rs; AmbientPage.State.cs) | AMB-44 | same |
| C-158 | `screen` `pause`: `lighting` or `screen`; `enable`, `forever`, `sunrise`, `duration` with 1, 5, 15, 30, 60, 180, 360, 720 or 1440 minutes | OfficeScreen.h:349-353,367 | Same (`screen.rs`, `pause`, `PAUSES`) | AMB-17 | **same** |
| C-159 | `screen` `save` with `revision` and `settings` | OfficeScreen.h:354-357 | Same (`screen.rs`, `command`) | AMB-17 | **same** |
| C-160 | `screen` `managed` with `enabled` | OfficeScreen.h:358-360 | Same | AMB-17 | **same** |
| C-161 | `screen` `preview` begins or ends it | OfficeScreen.h:361 | Same | AMB-27 | **same** |
| C-162 | `screen` `offset`: `temperature_offset` up to 5000, `brightness_offset` up to 1, both ways | OfficeScreen.h:363 | Same limits | AMB-17 | **same** |
| C-163 | `screen` `offset_reset` | OfficeScreen.h:362 | Same | AMB-17 | **same** |
| C-164 | `awake` `mode`: `automatic`, `off`, `indefinite`, `interval` with 1 to 4294967295 `seconds`, `expiration` with `until_ms` | OfficeAwake.h:79-87 | Same (`awake.rs`, `command`) | AMB-18 | **same**: `intervals` for the list is new |
| C-165 | `awake` `display` with `enabled` | OfficeAwake.h:88 | Same | AMB-18 | **same** |
| C-166 | `intensity` for `master`, `fullscreen`, `device`, `night`, 0 to 100; `null` for `night` follows the screen | OfficeAmbience.cpp:899-928 | Same (`control.rs`, `set_intensity`) | AMB-16 | **same** |
| C-167 | `recover`: takes the picture anew; when a light of the map is missing, all lights are looked for; else the lights are taken over again; answers `rescan` | OfficeAmbience.cpp:929-937 | Start again (recover) takes the picture anew, looks for all lights when any light of the map is missing, also one that does not follow, else takes the lights over again; the answer has rescan (control.rs) | AMB-37 | same |
| C-168 | `pause_output` pauses the lights or ends that; answers `paused` | OfficeAmbience.cpp:938 | Same | AMB-11 | **same** |
| C-169 | `stop_test` | OfficeAmbience.cpp:940 | Same, also for one numbered test | AMB-11 | **same** |
| C-170 | `preview_standby` | OfficeAmbience.cpp:941 | Same | AMB-14 | **same** |
| C-171 | `identify_all`, two seconds | OfficeAmbience.cpp:942 | Same (`engine.rs`, `IDENTIFY`) | AMB-28 | **same** |
| C-172 | `identify` with `device`, two seconds | OfficeAmbience.cpp:943-949 | Same | AMB-28 | **same** |
| C-173 | `calibrate` | OfficeAmbience.cpp:950 | Same | AMB-40 | **same** |
| C-174 | `save` with `revision`, `settings`, `layout`; refused when changed elsewhere | OfficeAmbience.cpp:951-976 | Same (`control.rs`, `save`) | AMB-11 | **same** |
| C-175 | Errors "Unknown control command", "Unknown physical device", "Unknown intensity target" and values out of range | OfficeAmbience.cpp:904-921,951 | Unknown command, unknown light, unknown level and values outside 0 to 100 are each refused with words of their own (control.rs) | AMB-11 | same |
| C-176 | `hardware` `rescan` | OfficeAmbience.cpp:1024 | Look again starts a search with either program. While one runs, another request is accepted and does not begin it twice; the button shows the percent (control/profiles.rs; AmbientDevicesTab.cs) | AMB-44 | same |
| C-177 | `hardware` `profile_save` and `profile_load` | OfficeAmbience.cpp:1025-1042 | Profiles are saved, loaded and, with the own engine, removed. They are checked whole before anything changes, refused during a test, and an unknown or unreadable one is said (control/profiles.rs; AmbientDevicesTab.cs) | AMB-47 | same |
| C-178 | `hardware` `ambience`: a light follows the screen again | OfficeAmbience.cpp:1048 | The switch on the light's card lets it follow the screen again, as part of the draft; a light of the OpenRGB program that shows its own effect is given back at once (AmbientDevicesTab.cs; AmbientHardware.cs GiveBackAsync) | AMB-22, AMB-28 | same |
| C-179 | `hardware` `mode`: a light shows an effect of its own | OfficeAmbience.cpp:1049 | Effect gives a light an effect of its own, with speed, brightness, direction and colours. A light that is another one by then is refused, and the choice stays to be tried again (control/hardware.rs; AmbientDevicesTab.cs) | AMB-45 | same |
| C-180 | `hardware` `mode` for one zone of a light that has effects by zone | OfficeAmbience.cpp:1036,1049 | Only with OpenRGB: the effect dialog has a list For with the whole light and each part that has effects. No light of the own engine has effects by zone (AmbientDevicesTab.cs; Thermals/LightEffectDialog.cs; AmbientHardware.cs) | AMB-45 | same |
| C-181 | `hardware` `save_mode`: writes the running effect into the light's memory when told to | OfficeAmbience.cpp:1050-1051 | Only with OpenRGB: Keep in the light writes the running effect into the light's memory, shown where the effect is saved only when told to (AmbientDevicesTab.Card.cs; AmbientHardware.cs KeepAsync) | AMB-21, AMB-45 | same |
| C-182 | `hardware` `resize`: number of LEDs of a zone that can be resized | OfficeAmbience.cpp:1052-1055 | Only with OpenRGB: Zones in the window of a light has the number of LEDs for each zone that can be resized, with its limits, for a light that is not in the light map (AmbientLightDialog.Hardware.cs Size; AmbientZones.cs ResizeAsync) | AMB-44 | same |
| C-183 | `hardware` `configuration`: a driver's own options, for a light or a zone | OfficeAmbience.cpp:1056-1063 | Only with OpenRGB: Driver in the window of a light has the driver's options of the light and of each zone, checked before sending. Mapped lights and descriptions that cannot be checked are refused with words (AmbientLightDialog.Hardware.cs; AmbientOptions.cs Wrong; AmbientZones.cs) | AMB-44 | same |

## 15. Control interface: fields of the snapshot

Everything in `status` is shown on the Lights tab under Details (`Ambient/AmbientPage.State.cs`, `Lines`), so a field that is not sent is not seen there.

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
| --- | --- | --- | --- | --- | --- |
| C-184 | `revision`, `online`, `settings`, `intensity`, `layout`, `default_layout`, `colors`, `effective_regions`, `preview_png`, `preview_generation`, `preview_blur`, `preview_error`, `test_mode` | OfficeAmbience.cpp:878-880 | Same names (`control.rs`, `snapshot`) | AMB-11 | **same** |
| C-185 | `preview_encodes` and `preview_encode_ms` | OfficeAmbience.cpp:879 | The state has preview_encodes and preview_encode_ms (control.rs; capture.rs) | AMB-37 | same |
| C-186 | `screen`: `managed`, both pauses, `automatic_pause`, `temperature`, `brightness`, both targets, `gamma_valid`, `night_weight`, display counts, `error`, `hotkey_error`, `preview`, `sunrise`, `sunset`, `revision` | OfficeScreen.h:336 | Same names (`screen.rs`, `status`) | AMB-17 | **same** |
| C-187 | `screen`: `settings`, both offsets, `cycle_seconds`, `cycle_times`, `cycle_state` | OfficeScreen.h:339-344 | Same names (`screen.rs`, `snapshot`) | AMB-27 | **same**: `imported` is row C-91 |
| C-188 | `awake`: mode, end, intervals, `required`, `active`, `display_required`, `system_required`, `error` | OfficeAwake.h:76 | Same names (`awake.rs`, `status`) | AMB-18 | **same** |
| C-189 | `mode`, `rest_reason`, `source_generation`, `capture_paused`, `capture_active`, `capture_releases_pending`, `fullscreen_active`, `fullscreen_executable`, `fullscreen_profile`, `intensity_muted` | OfficeAmbience.cpp:1498-1507 | Same names (`engine.rs`, `report`) | AMB-37 | **same** |
| C-190 | `output_paused`, `devices`, `leds`, `online_devices`, `controller_error`, `error`, `diagnostic_error`, `has_valid_frame` | OfficeAmbience.cpp:1510-1520 | Same names (`engine.rs`, `report`; `control.rs`, `status`) | AMB-37 | **same** |
| C-191 | `output_frames`, `output_fps`, `input_frames`, `changed_input_frames`, `sampling_passes`, `gpu_processing_ms`, `device_submissions` | OfficeAmbience.cpp:1511-1517 | Same names (`engine.rs`, `report`) | AMB-37 | **same** |
| C-192 | `display_brightness_factor` and `display_brightness_error` | OfficeAmbience.cpp:1500-1501 | Same names | AMB-37 | **same** |
| C-193 | `display_brightness_valid` | OfficeAmbience.cpp:1501 | The state tells display_brightness_valid beside the error, and State on the Lights page says whether the brightness is read now, was read last, or was never read (engine.rs; levels.rs; AmbientState.cs DisplaySay) | AMB-37 | same |
| C-194 | `standby`: at rest or in the standby preview | OfficeAmbience.cpp:1498 | `rest_reason` and `test_mode` say it, and say which | AMB-37 | **same** |
| C-195 | `display_brightness_display`: which display the brightness is read from | OfficeAmbience.cpp:1502 | The state has display_brightness_display, the name of the display the brightness is read from (engine.rs) | AMB-37 | same |
| C-196 | `capture_display` and `capture_bounds`: which display is looked at, and its place | OfficeAmbience.cpp:1499,1503 | The state has capture_display and capture_bounds (engine.rs) | AMB-37 | same |
| C-197 | `monitor_policy`: "primary" | OfficeAmbience.cpp:1499 | Only as the setting `monitor` | AMB-12 | **same**: told by the setting |
| C-198 | `input_desktop`: name of the desktop that has the input | OfficeAmbience.cpp:1498 | The state has input_desktop, the name of the desktop that has the input (engine.rs) | AMB-37 | same |
| C-199 | `source_hwnd`: number of the window that is captured | OfficeAmbience.cpp:1498 | The state has source_hwnd, the number of the captured window (engine.rs) | AMB-37 | same |
| C-200 | `rest_resume`: held, awaiting input, whether the input can be read, both input times | OfficeAmbience.cpp:1499, OfficeRest.h:47-48 | rest_resume has held, awaiting_input, input_query_ok, both input times and the error (rest.rs status; engine.rs) | AMB-37 | same |
| C-201 | `wallpaper_image_submitted`, `wallpaper_image_load_ms`, `wallpaper_image_error` | OfficeAmbience.cpp:1508-1509 | The state has wallpaper_image_submitted, wallpaper_image_load_ms and wallpaper_image_error, readable under State, Details (engine.rs; AmbientPage.State.cs) | AMB-37 | same |
| C-202 | `skipped_input_frames` | OfficeAmbience.cpp:1513 | Only as `input_frames` less `changed_input_frames` | AMB-37 | **same**: the difference of two numbers that are sent |
| C-203 | `led_writes` | OfficeAmbience.cpp:1514 | The state counts led_writes (engine.rs) | AMB-37 | same |
| C-204 | `callback_to_native_submit_ms` and `native_submit_ms`: time from picture to light, and of the writing | OfficeAmbience.cpp:1515 | The state has callback_to_native_submit_ms and native_submit_ms, both measured at the hand-over to the lights (engine.rs) | AMB-37 | same |
| C-205 | `frame_age_ms`: age of the last picture | OfficeAmbience.cpp:1516 | The state has frame_age_ms, the age of the last picture (engine.rs) | AMB-37 | same |
| C-206 | `first_frame_after_switch_ms` | OfficeAmbience.cpp:1519 | The state has first_frame_after_switch_ms (engine.rs) | AMB-37 | same |
| C-207 | `output_thread` and `application_model` | OfficeAmbience.cpp:1510 | The state has output_thread and application_model (engine.rs) | AMB-37 | same |
| C-208 | `updated_utc`: when the state was made; `status_file_cadence` | OfficeAmbience.cpp:1520-1521 | The state has updated_utc and status_file_cadence (engine.rs) | AMB-37 | same |

## 16. Settings keys of the lights

All in the old `office-ambience.json` and in `save`; now in `lights.json`, part `lights` (`control.rs`, `defaults`; `config.rs`, `Settings::read`).

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
| --- | --- | --- | --- | --- | --- |
| C-209 | `monitor`: only "primary" | OfficeAmbience.cpp:854,1088 | Same; anything else is refused | AMB-12 | **same** |
| C-210 | `enabled`: true | OfficeAmbience.cpp:855,1091 | Same | AMB-29 | **same** |
| C-211 | `fps`: whole number 1 to 60, 15 | OfficeAmbience.cpp:855,1089 | Same | AMB-14 | **same** |
| C-212 | `smoothing_ms`: 0 to 2000, 140 | OfficeAmbience.cpp:857-858,1090 | Same | AMB-14 | **same** |
| C-213 | `strategy`: mapped, fixed, adaptive, percentile, dominant; mapped | OfficeProcessing.h:10,23 | Same | AMB-13 | **same** |
| C-214 | `depth`: 0.1 to 50, 10 | OfficeProcessing.h:10,26 | Same | AMB-38 | **same** |
| C-215 | `adaptive_min`: 0.1 to 50, 3; not above the maximum | OfficeProcessing.h:10,26,33 | Same | AMB-38 | **same** |
| C-216 | `adaptive_max`: 0.1 to 50, 20 | OfficeProcessing.h:10,26 | Same | AMB-38 | **same** |
| C-217 | `black_bar_detect`: false | OfficeProcessing.h:11 | Same | AMB-13 | **same** |
| C-218 | `blur`: 0 to 10, 0 | OfficeProcessing.h:11,27 | Same | AMB-38 | **same** |
| C-219 | `saturation`: 0 to 2.5, 1 | OfficeProcessing.h:11,27 | Same | AMB-13 | **same** |
| C-220 | `brightness`: 0 to 2, 1 | OfficeProcessing.h:11,27 | Same | AMB-13 | **same** |
| C-221 | `follow_display_brightness`: true | OfficeProcessing.h:11 | Same | AMB-16 | **same** |
| C-222 | `lighting_intensity`: 0 to 100, 100 | OfficeProcessing.h:12,27 | Same | AMB-16 | **same** |
| C-223 | `fullscreen_intensity`: 0 to 100, 50 | OfficeProcessing.h:12,27 | Same | AMB-16 | **same** |
| C-224 | `device_intensity`: 0 to 100 by light, 100 when not set | OfficeProcessing.h:12,36-37 | Same | AMB-16 | **same** |
| C-225 | `device_night_level`: 0 to 100 by light, follows when not set | OfficeProcessing.h:12,39-40 | Same | AMB-16 | **same** |
| C-226 | `fullscreen_profiles`: by program file ending in .exe, 0 to 100 by light | OfficeProcessing.h:13,35, OfficeFullscreenProfiles.h | Same (`config.rs`, `is_program`) | AMB-16 | **same** |
| C-227 | `min_luminance`: 0 to 255, 0 | OfficeProcessing.h:14,28 | Same | AMB-38 | **same** |
| C-228 | `ema_alpha`: 0.05 to 1, 0.35 | OfficeProcessing.h:14,28 | Same | AMB-14 | **same** |
| C-229 | `scene_cut`: 0 to 255, 255 | OfficeProcessing.h:14,28 | Same | AMB-38 | **same** |
| C-230 | `smoothing_mode`: time or ema; time | OfficeProcessing.h:15,43 | Same | AMB-14 | **same** |
| C-231 | `standby`: hold, fade, dim, pulse, rotate, aurora, ember, off; hold | OfficeProcessing.h:15,44 | Same | AMB-14 | **same** |
| C-232 | `standby_brightness`: 0 to 1, 0.15 | OfficeProcessing.h:15,29 | Same | AMB-14 | **same** |
| C-233 | `effect_center_x` and `effect_center_y`: 0 to 1, 0.5 | OfficeProcessing.h:16,29 | Same | AMB-40 | **same** |
| C-234 | `layout`: areas, `rotation_quarters` 0 to 3, group names of 1 to 120 bytes, `enabled` for lights and groups; ids and counts fixed | OfficeAmbience.cpp:830-848 | Same (`map.rs`, `check`; `config.rs`, `read_map`) | AMB-26 | **same** |
| C-235 | A file that was edited by hand meanwhile is not overwritten, and that is said | OfficeAmbience.cpp:981-982 | Same (`store.rs`, `set`) | AMB-11 | **same** |
| C-236 | Defaults are filled in without writing them into the file | OfficeAmbience.cpp:958-962 | Same (`control.rs`, `keep`) | AMB-11 | **same** |

## 17. Settings keys of the warm screen and keep awake

Old `office-screen.json` and `office-awake.json`; now the parts `screen` and `awake` of `lights.json`.

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
| --- | --- | --- | --- | --- | --- |
| C-237 | `DayConfiguration` and `NightConfiguration` with `Temperature` 500 to 20000 (6600, 3900) and `Brightness` 0.1 to 1 (1, 0.85) | OfficeScreen.h:103,115 | Same (`screen.rs`, `defaults`, `Rules::read`) | AMB-17 | **same** |
| C-238 | `ConfigurationTransitionDuration` up to 3 hours, 00:40:00 | OfficeScreen.h:105,115 | Same | AMB-17 | **same** |
| C-239 | `ConfigurationTransitionOffset` 0 to 1, 0 | OfficeScreen.h:105,115 | Same | AMB-17 | **same** |
| C-240 | `ConfigurationSmoothingMaxDuration` up to 60 s, 00:00:05 | OfficeScreen.h:105,115 | Same | AMB-17 | **same** |
| C-241 | `IsManualSunriseSunsetEnabled` true, `ManualSunriseTime` 07:20:00, `ManualSunsetTime` 16:30:00 | OfficeScreen.h:106-107,115 | Same | AMB-17 | **same** |
| C-242 | `Location` with `Latitude` -90 to 90 and `Longitude` -180 to 180, none | OfficeScreen.h:109-110,115 | Same | AMB-17 | **same** |
| C-243 | `IsDefaultToDayConfigurationEnabled` false, `IsConfigurationSmoothingEnabled` true, `IsPauseWhenFullScreenEnabled` false, `IsGammaPollingEnabled` false, `IsApplicationWhitelistEnabled` false | OfficeScreen.h:106,115 | Same | AMB-17 | **same** |
| C-244 | `WhitelistedApplications`, up to 200 with `ExecutableFilePath` | OfficeScreen.h:112,115 | Same | AMB-17 | **same** |
| C-245 | Seven shortcut keys: `ToggleHotKey`, `FocusWindowHotKey`, `Increase-` and `DecreaseTemperatureOffsetHotKey`, `Increase-` and `DecreaseBrightnessOffsetHotKey`, `ResetConfigurationOffsetHotKey` | OfficeScreen.h:113,225 | Same names (`shortcuts.rs`, `NAMES`) | AMB-17 | **same**: an unknown key is row C-85 |
| C-246 | `managed` false, `temperature_offset` 0, `brightness_offset` 0 | OfficeScreen.h:267 | Same | AMB-17 | **same** |
| C-247 | `lighting_pause` and `screen_pause`: `kind` none, duration, sunrise or forever, `started`, `until` | OfficeScreenPolicy.h:55-61 | Same (`day.rs`, `Pause`) | AMB-17 | **same** |
| C-248 | Keep awake: `mode` automatic, `keep_screen_on` false, `until_ms` 0, `interval_seconds`, `intervals` with `label` and `seconds` | OfficeAwake.h:18-19,55-57,83 | Keep awake begins with the same defaults and stores the same values; that the settings came from PowerToys is kept as imported (awake.rs; inherit.rs) | AMB-18 | same |

## 18. Log and state file

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
| --- | --- | --- | --- | --- | --- |
| C-249 | Log of events, one JSON line each, eight files of 4 MiB, written through at once | OfficeJournal.h:45-56 | Same, `lights.jsonl` (`log.rs`) | AMB-34 | **same** |
| C-250 | A log that cannot be written is told in `diagnostic_error` | OfficeJournal.h:58,71 | Same, and as "Log" in State (`Ambient/AmbientPage.State.cs`, `ShowDoing`) | AMB-37 | **same** |
| C-251 | Each line has `utc`, `elapsed_ms`, `pid`, `tid`, `uptime_ms`, `session`, `sequence`, `build`, `event`, `data` | OfficeJournal.h:62-65 | Each log line has the time, elapsed and uptime, process, thread, session, sequence, build, event and data (log.rs) | AMB-34 | same |
| C-252 | `health` with the whole state every 10 s, also at rest | OfficeAmbience.cpp:1493-1494 | health with the whole state is written every 10 s, also at rest (control/state.rs; control.rs) | AMB-34, AMB-33 | same |
| C-253 | `awake_transition` when keep awake begins or ends | OfficeAmbience.cpp:1308 | awake_transition is written when keep awake begins, changes or ends (control.rs) | AMB-34 | same |
| C-254 | `intensity_applied`, `night_level_applied` and `settings_applied` with light, value and revision | OfficeAmbience.cpp:910,926,974 | `control_action` has command, target, light, value and revision, for saved settings the update rate, and the error of what was refused (control.rs `answer`) | AMB-34 | same |
| C-255 | `source_switch_begin` and `_complete` with the program's name, window class, process number, display and bounds | OfficeAmbience.cpp:1340,1352 | source_switch_begin and source_switch_complete have the program, window class, process number, display and bounds (engine.rs) | AMB-34 | same |
| C-256 | `input_desktop` and `desktop_switch` | OfficeAmbience.cpp:1072,1299 | Both input_desktop and desktop_switch are written to the log (engine.rs; events.rs) | AMB-34 | same |
| C-257 | Begin and end of each capture step: graphics device, item, pool, start, stop, resize, release | OfficeAmbience.cpp:578-709 | Begin and end of each step, with the graphics card and its driver (capture.rs `live`, `card`) | AMB-34 | same |
| C-258 | Session, display power and wake events | OfficeAmbience.cpp:786,798 | `windows_event` with message and state (`events.rs`) | AMB-34 | **same** |
| C-259 | `rest_transition`, `rest_resume_gate` | OfficeAmbience.cpp:1256,1380 | `rest_transition`, also to and from "awaiting-user-input" (`engine.rs`, `note_rest`) | AMB-34 | **same** |
| C-260 | `fullscreen_profile_transition`, `capture_pause`, `display_brightness` | OfficeAmbience.cpp:1286,1368,1401 | `fullscreen`, `capture_pause`, `display_brightness` (`engine.rs`) | AMB-34 | **same** |
| C-261 | `device_added`, `device_availability` | OfficeAmbience.cpp:1136,1217 | `light` with online, LEDs and error (`control.rs`, `keep_lights`) | AMB-34 | **same** |
| C-262 | `detection_started`, `recover_rescan`, `stream_reassert` | OfficeAmbience.cpp:934,1195,1203 | detection_started, recover_rescan and stream_reassert are written to the log (control/profiles.rs; control.rs; engine.rs) | AMB-34 | same |
| C-263 | Start and end: `owner_start`, `owner_stop_begin`, `owner_stop_complete` | OfficeAmbience.cpp:1081,1180,1187 | `engine_start`, `lights_released`, `engine_end` (`life.rs`; `control.rs`, `end`) | AMB-34 | **same** |
| C-264 | `wallpaper_image_ready`, `wallpaper_image_error` | OfficeAmbience.cpp:1324,1330 | `wallpaper_ready`, `wallpaper_error` (`engine.rs`) | AMB-34 | **same** |
| C-265 | `wallpaper_image_submitted`, `wallpaper_image_replaced` | OfficeAmbience.cpp:1410,1482 | wallpaper_image_submitted and wallpaper_image_replaced are written to the log (engine.rs) | AMB-34 | same |
| C-266 | `screen_event_error`: an error while the warm screen answers Windows or a shortcut | OfficeAmbience.cpp:783 | screen_event_error is written when the warm screen fails at the clock or at a shortcut (control.rs) | AMB-34 | same |
| C-267 | `office-ambience-status.json`: the last state as a file, written when it changes; readable after a crash | OfficeAmbience.cpp:1523-1551 | The last state is kept in lights-status.json, written when it changed and once more at the end, so it can be read after a crash (control/state.rs; control.rs) | AMB-37 | same |
