# List A, continued: animations, what runs by itself, the older settings page

Compared again after the open rows were built. What each of them was settled by, and why some are left out, is in [AMBILIGHT-PARITY.md](../AMBILIGHT-PARITY.md), "Open rows". Rows A-1 to A-165 are in [page and tray](page-and-tray.md), with the names and verdicts that are used here. Numbers in brackets are defaults.

## 15. Animations page

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-166 | A first page: what it is, how to use it for the lights (maximise or make it fullscreen on the main display, restore it to return to the wallpaper), close the tab when done | third_party/ed-preview/index.html | vendor/EDAmbilight/index.html is now the landing page explaining what it is, that the browser must be maximised or fullscreen on the main display, restoring returns to wallpaper, and closing the tab when done (vendor/EDAmbilight/index.html; AmbientMapTab.cs AnimationsPage) | AMB-41 | same |
| A-167 | Credits with a link to the licence on that page | third_party/ed-preview/index.html | vendor/EDAmbilight/index.html includes the EDAmbilight 1.2.0 credit with a link to LICENSE, and Settings About credits it in-app (vendor/EDAmbilight/index.html; SettingsWindow.xaml) | AMB-41 | same |
| A-168 | Effects Plasma (at first), Fluid, Aurora, Lava, Neon, Flame, keys 1 to 6 | preview.html:266-273, 1756-1773 | The same file (vendor/EDAmbilight/preview.html) | AMB-41 | same |
| A-169 | Speed 0 to 100 (45), Scale 10 to 100 (50), Amplitude 0 to 100 (60), Noise (0), Turbulence (50) and its speed (50), each 0 to 100 | preview.html:284-289 | The same file | AMB-41 | same |
| A-170 | Particles Off, Orbs, Fireworks (at first), Embers, Comets, Flares; Rate (30), Size (35), Glow (65), Gravity (45), each 0 to 100 | preview.html:293-306 | The same file | AMB-41 | same |
| A-171 | Palette Rainbow (at first), Fire, Ocean, Neon, Sunset; Shift (0) and Cycle (25), each 0 to 100 | preview.html:311-331 | The same file | AMB-41 | same |
| A-172 | Saturation 0 to 200 (100), Contrast 50 to 150 (100), Vignette 0 to 100 (0), Rotation -100 to 100 (0), Kaleidoscope off (at first), 2, 4, 6, 8, Quality 50, 75, 100 percent (at first) or the screen's own | preview.html:334-359 | The same file | AMB-41 | same |
| A-173 | Music: load or drop a file; its name, "No file — drop audio anywhere", loading and an error for one that cannot be read; bars for bass, middle, treble; bindings: bass to amplitude, speed or noise, middle to cycle, scale or noise, treble to noise or glow, beat to burst or shift, or off (all at first); play, seek 0 to 1000 (0), volume 0 to 100 (80), play and seek only with a file; Space, M for mute, left and right by 5 s | preview.html:362-426, 1756-1773 | The same file | AMB-41 | same |
| A-174 | Visualisers: opacity 10 to 100 (80); Spectrum (the only one on at first) with 16 to 96 bars (64), 5 to 80 high (28), 0 to 95 smoothing (72), as bars (at first), mirror or filled; Waveform 5 to 100 high (60), 1 to 8 thick (2), as line (at first), mirror or circle; VU 10 to 50 wide (22), as segments (at first), gradient or neon | preview.html:430-483 | The same file | AMB-41 | same |
| A-175 | Own presets with a number: save, choose, delete, reset; saving and deleting are confirmed in words, choosing and reset act at once | preview.html:486-492 | The same file | AMB-41 | same |
| A-176 | Fullscreen (F), hide the controls (H), they fade after 4 s, frames per second, last state is kept | preview.html:493, 1750, 1845 | The same file | AMB-41 | same |
| A-177 | "Back" returns to the first page, out of fullscreen too; it has no key | preview.html:1636 | "Back" in preview.html exits fullscreen if active and navigates to index.html, with no keyboard shortcut (vendor/EDAmbilight/preview.html goBack) | AMB-41 | same |
| A-178 | "WebGL not available" with a Back button | preview.html:248-257 | The "WebGL not available" error box in preview.html includes a Back link to index.html (vendor/EDAmbilight/preview.html) | AMB-41 | same |

## 16. What it does without a control

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-179 | Always Windows' main display, looked up again at every change | OfficeAmbience.cpp:96-107, 1289 | Same (source.rs, engine.rs) | AMB-12 | same |
| A-180 | Order: screensaver started by hand, then a maximised or fullscreen program on the main display, then the live wallpaper, before it Windows' wallpaper picture | OfficeAmbience.cpp:1301-1332 | Same | AMB-12 | same |
| A-181 | Live wallpaper of the known wallpaper programs, only without desktop icons over it | OfficeAmbience.cpp:91-95, 119-140 | Same (source.rs `RENDERERS`, `icons`) | AMB-12 | same |
| A-182 | Without a live wallpaper it waits and holds the last colours | OfficeAmbience.cpp:1335-1345 | Follows Windows' wallpaper picture, also a newly chosen one (engine.rs) | AMB-12 | better, replaces it: right colours instead of old ones |
| A-183 | Fullscreen means: covers the display within 2 px and is no ordinary maximised window | OfficeAmbience.cpp:141-149 | Same (source.rs) | AMB-12, AMB-16 | same |
| A-184 | Dark on lock, display off, sleep, secure desktop, no main display, automatic screensaver | OfficeAmbience.cpp:1300, 1355-1357 | Same reasons (rest.rs) | AMB-15 | same |
| A-185 | After an automatic screensaver dark until there was real input, also over a restart | OfficeRest.h | Same (rest.rs) | AMB-15 | same |
| A-186 | No capture while off, paused or all levels 0 | OfficeAmbience.cpp:1262, 1311-1317 | Same (engine.rs) | AMB-33 | same |
| A-187 | A capture that fails is tried again after a second | OfficeAmbience.cpp:1351 | Same (engine.rs) | AMB-12 | same |
| A-188 | "Recover" also searches missing lights and renews the stream of network lights | OfficeAmbience.cpp:929-937 | Same (control.rs) | AMB-37 | same |
| A-189 | New lights join by themselves | OfficeAmbience.cpp:1231-1249 | Same (control.rs) | AMB-24 | same |
| A-190 | Identify lasts two seconds | OfficeAmbience.cpp:942-948 | Same (control.rs) | AMB-44 | same |
| A-191 | All levels multiply; a program's level replaces the fullscreen level; a night level replaces the display's brightness | OfficeAmbience.cpp:986-1003 | Same (levels.rs) | AMB-16 | same |
| A-192 | At its end the screen's colours are put back and the lights are let go of | OfficeAmbience.cpp:1179-1188 | Same, and it waits a moment for each light (control.rs `end`) | AMB-10 | same |

## 17. The plugin's older settings page

This page appears only when the file `office-ambience.json` does not exist (OpenRGBAmbientPlugin.cpp:91-95, 122-143). It is listed because it is in the old program's source.

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-193 | Choice of the display | SettingsTab.cpp:24-47 | Always the main display; the engine refuses another (control.rs) | AMB-12 | left out: a setting of the plugin's older settings page, which Office Ambilight does not have |
| A-194 | "Preview" of the picture and the colours | SettingsTab.cpp:49-69 | Light map | AMB-40 | better, replaces it: with areas and all lights |
| A-195 | "Display color temperature" from 1000 K in steps of 100 | SettingsTab.cpp:71-85 | No correction of the lights' white (searched config.rs, sample.rs, AmbientSettings*.cs); warm and cool are for the screen only | AMB-13 | left out: a setting of the plugin's older settings page, which Office Ambilight does not have |
| A-196 | "Cool white LED compensation", default on | SettingsTab.cpp:87-92; OpenRGBAmbientPlugin.cpp:221 | None (searched as above) | AMB-13 | left out: a setting of the plugin's older settings page, which Office Ambilight does not have |
| A-197 | "Smooth transitions" with a weight 1 to 99 | SettingsTab.cpp:94-114 | Settings, "How changes are smoothed" and "Share of the new picture" | AMB-14 | same |
| A-198 | "Color correction" with saturation 0 to 300 % | SettingsTab.cpp:118-138 | "Colour strength", 0 to 250 % | AMB-38 | left out: a setting of the plugin's older settings page, which Office Ambilight does not have |
| A-199 | "Wall color": a colour the light falls on, evened out | SettingsTab.cpp:140-175; OpenRGBAmbientPlugin.cpp:232-238 | None (searched as above) | AMB-13 | left out: a setting of the plugin's older settings page, which Office Ambilight does not have |
| A-200 | "Brightness" 0 to 100 with a tick | SettingsTab.cpp:177-205 | "Brightness", 0 to 200 % | AMB-38 | same |
| A-201 | List of lights, and for each the LEDs of the four edges | DeviceList.cpp; RegionsWidget.cpp:158-168, 314 | Light map: a free area for each LED, and "Place along" an edge | AMB-26 | better, replaces it: not only edges |
| A-202 | Lights go black at the end of the Windows session | OpenRGBAmbientPlugin.cpp:25-43, 343-371 | The lights are let go of and show what they show without a program (control.rs `end`) | AMB-10 | left out: a switch of the plugin's older settings page, which Office Ambilight does not have |
| A-203 | Capture pauses while the page is open | OpenRGBAmbientPlugin.cpp:122-143 | The lights go on, so that a change is seen | AMB-29 | better, replaces it: the effect of a change is visible |
