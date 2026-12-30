# List A: page, settings, tray, mixer, standby, animations, log

Compared again after the open rows were built. What each of them was settled by, and why some are left out, is in [AMBILIGHT-PARITY.md](../AMBILIGHT-PARITY.md), "Open rows".

Old program: Office Ambilight 1.1-office.0.9.24 (OpenRGB-Ambient at 2fb7f47). New program: Pathweft, branch with AMB-36 to AMB-48. Both were read as source; nothing was run. Topology, Day and night, Devices and the hardware dialog have lists of their own and appear here only where the window, the tray or the first page shows them.

"Settings" in the column "In Pathweft" means Settings, Lights. "Lights tab", "Light map", "Day and night" and "Devices" are the tabs of the Lights page. Files without a folder in that column are in `Ambient/`; engine files are in `native/pathweft-lights/src/`.

Rows from A-166 on are in [animations and what runs by itself](animations-and-rest.md).

Verdicts: **same**, **better, replaces it**, **differs** (something is less), **missing**.

## 1. Window, header and navigation

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-1 | A window of its own, "Office Ambilight · OpenRGB", starts at 1440 x 900, at least 1000 x 700 | OfficeControl.cpp:897 | The Lights page in Pathweft's window, in place of the files; cards go under each other below 760 px (AmbientPage constructor) | AMB-25, AMB-02 | same: a page instead of a window |
| A-2 | Own title bar with minimise, maximise, close, drag, snap and resize edges | OfficeWindow.h:18-138; OfficePanelViews.inc:41 | Pathweft's own title bar | AMB-02 | same |
| A-3 | App icon, a light bulb | OfficePanelViews.inc:16 | Light bulb in the toolbar with a sign for on and off and the tooltip "Lights: on / off until ... / off" (MainWindow.Ambient.cs) | AMB-02 | better, replaces it: the bulb also tells the state |
| A-4 | Rail with Control, Day/Night, Topology, Devices, Settings, Preview, Help; the present one is marked, hover and keyboard focus are drawn | OfficePanelViews.inc:30-33; OfficeStyle.h:116-128 | Four cards as tabs: Lights, Light map, Day and night, Devices (AmbientPage.Tabs.cs); a Settings button on the page; Help is Pathweft's Help window. Preview is part of Light map | AMB-25 | same: tabs instead of a rail |
| A-5 | Version at the foot of the rail, "development" without a build file | OfficePanelViews.inc:17-19, 34 | Settings, About: Pathweft's version. The engine's own version is in the log line `engine_start` (life.rs `run`) | - | same |
| A-6 | Title and subtitle for each page, subtitle hidden below 1200 px | OfficePanelViews.inc:129; OfficeControl.cpp:921 | Heading of the page and name of the tab (AmbientPage.Tabs.cs) | AMB-25 | same: without the subtitles, which only repeat the page's name |
| A-7 | Header words "Connecting to OpenRGB..." and then "Connected" in green, tooltip "Native OpenRGB owner" | OfficeControl.cpp:421, 542 | The Lights tab's State card names the answering program ("Program: Pathweft" or "OpenRGB") alongside its live state ("On", "Dark: ...", etc.) (AmbientPage.State.cs ShowDoing) | AMB-37 | same |
| A-8 | "Connection needs attention" in orange, tooltip with the error | OfficeControl.cpp:538 | The message line under the cards of the Lights tab: the refusal, the reason it cannot be reached, or "The light program is not running." (AmbientPage.ShowState) | AMB-05, AMB-07 | same: the text itself instead of a tooltip |
| A-9 | Icon button "Capture diagnostics" in the header of every page | OfficePanelViews.inc:40 | Lights tab, State, Details (AmbientPage.State.cs BuildState) | AMB-37 | same: on the first tab |
| A-10 | Emblem with slowly moving rings in the status card and on the connection page | OfficePanelViews.inc:48, 128; OfficeStyle.h:138-140 | No emblem on the page | - | left out: a decoration without a function |

## 2. Footer: draft, saving, reloading

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-11 | "Saved" or "Unsaved changes" on Control, Topology and Preview | OfficePanelViews.inc:129; OfficeControl.cpp:473, 586 | "Unsaved changes" with Save and Discard appears in the Lights page header and in Settings for both the lights/map draft and the warm-screen draft; tabs also show "Unsaved changes" on their cards (AmbientDraftBar.cs; AmbientPage.Tabs.cs ShowCards) | AMB-07, AMB-26 | same |
| A-12 | "Apply settings" for all changed values together | OfficePanelViews.inc:44; OfficeControl.cpp:757-768 | Light map and output settings share one draft (and warm screen has its own draft) applied together with Save; immediate controls (levels, pauses, awake) still apply live (AmbientDrafts.cs SaveLightsAsync, SaveScreenAsync) | AMB-07, AMB-29 | same |
| A-13 | Values and presets can be tried in the fields and dropped again with "Reload saved map" | OfficePanelViews.inc:24, 132 | Output settings, ready-made presets, and warm-screen settings are held in drafts and can be dropped with Discard without overwriting the saved values (AmbientDrafts.cs DiscardLights, DiscardScreen; AmbientSettings.Lists.cs BuildReadyMade) | AMB-29, AMB-38 | same |
| A-14 | "Save topology" | OfficePanelViews.inc:129 | "Save" on Light map (AmbientMapTab.cs) | AMB-26 | same |
| A-15 | The save button works only with changes and a connection | OfficeControl.cpp:473 | Save is only visible while there are unsaved changes and is disabled when the light program does not answer, with a tooltip and reason message (AmbientDraftBar.cs Show) | AMB-26 | same |
| A-16 | Question "Discard unsaved mapping changes?" before reloading | OfficePanelViews.inc:24, 132 | Discard asks for confirmation whenever Undo cannot restore everything (in Settings, for warm screen, or when output settings or external conflicts would be lost); map-only discards remain undoable via Ctrl+Z (AmbientDraftBar.cs Discard; AmbientDrafts.cs LosesLights) | AMB-39 | same |
| A-17 | "Settings changed in another panel. Reload before saving" | OfficeAmbience.cpp:952 | External changes to the same setting or light are detected and named ("Changed elsewhere too: ..."), holding Save and offering Discard or "Save all the same" (AmbientDrafts.cs LightsHeld, ScreenHeld, Held; AmbientDraftBar.cs Show) | AMB-07, AMB-26 | same |
| A-18 | "The private config was edited externally; restart the owner to reload it" | OfficeAmbience.cpp:982 | "The settings file was changed by another program; start the ambient lights again to use it" (store.rs `set`) | AMB-11 | same |
| A-19 | "Could not save settings; the active map is unchanged" | OfficeAmbience.cpp:984 | Stored first; when that fails nothing changes and the error is shown (store.rs `set`, control.rs) | AMB-11 | same |
| A-20 | Values out of range are refused with a sentence | OfficeProcessing.h:22-46; OfficeAmbience.cpp:853-862 | The controls cannot leave the range (AmbientSettings.Range); the engine checks too (config.rs) | AMB-11 | same |
| A-21 | "Adaptive minimum exceeds maximum depth" | OfficeProcessing.h:33 | The other value moves along (AmbientSettings.Lists.cs BuildSampling) | AMB-38 | better, replaces it: no refusal |
| A-22 | A draft stays while the window is hidden or a page is changed | OfficeControl.cpp:916 | Both the lights/map draft and the warm-screen draft live in shared AmbientDrafts and persist across tabs, page switches, Settings, and hiding the window to tray (AmbientDrafts.cs Shared; MainWindow.Ambient.cs LeaveLightsDraft) | AMB-26, AMB-44 | same |

## 3. Connection page

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-23 | "Connecting to OpenRGB", "Establishing the local lighting connection..." with a progress bar | OfficePanelViews.inc:23, 128 | When Pathweft's engine or OpenRGB has just started (within 30 s), AmbientPlace.Missing reports "The light program is starting." instead of "not running" (AmbientPlace.cs Missing, Say; AmbientClient.cs IsStarting) | AMB-05 | same |
| A-24 | "Connection unavailable" with the reason | OfficeControl.cpp:538 | "The light program is not running." or the reason, in the message line (AmbientPage.ShowState) | AMB-05 | same |
| A-25 | Reasons: owner not started, incompatible endpoint, invalid record, disconnected ("Your unsaved map is retained."), not connected | OfficeControl.cpp:102, 129-139 | AmbientPlace.Missing and Trouble distinguish starting, ended, unreadable record, protocol version mismatch, running without offering lights, and not running; unsaved drafts are retained when connection drops (AmbientPlace.cs Missing, Trouble; AmbientDraftBar.cs Show) | AMB-01, AMB-05 | same |
| A-26 | Button "Reconnect" | OfficePanelViews.inc:128 | Asked again each second by itself (AmbientPage poll); the helper starts a crashed engine again after 1, 5, 15 and 60 seconds (AmbientEngine.WatchAsync) | AMB-10 | better, replaces it: nobody has to press it |
| A-27 | "Continue to settings" without a connection | OfficePanelViews.inc:128 | The page's Settings button always works; Ambient lights can be switched there without an engine (AmbientSwitch.cs). The values themselves are hidden until an engine answers, as they were useless in the old one | AMB-06 | same |

## 4. Closing, start, shortcut and command line

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-28 | Closing the window hides it in the tray and the lights go on | OfficeControl.cpp:916 | Lights never depend on the window: the engine is a program of its own started by the helper (AmbientEngine.cs). Closing hides Pathweft or ends its window, as chosen in Settings | AMB-10 | better, replaces it: the lights also survive a crash or an end of the window |
| A-29 | Switch "Keep lighting running when closing the window", default on; when off, closing ends the lights | OfficePanelViews.inc:115; OfficeControl.cpp:916-919 | Settings has "The lights end with Pathweft's window" (default off, i.e., lights keep running when closing); when on, closing or hiding the window ends the lights and reopening starts them again (AmbientSettings.Lists.cs BuildFiles; AmbientEnd.cs WindowAsync, FollowAsync) | AMB-10 | same |
| A-30 | "Unsaved settings / Close without saving your changes?" when the window really closes | OfficeControl.cpp:917 | Closing or quitting Pathweft with an unsaved lights or warm-screen draft prompts "Save the changes to the lights?" with Save, Discard, and Cancel (or Discard/Cancel when disconnected) (MainWindow.Ambient.cs LeaveLightsDraft, SaveLightsAndLeaveAsync) | AMB-26 | same |
| A-31 | Closing ends a running test | OfficeControl.cpp:918 | A test ends when its view is left, minimised or closed, and by itself when nobody keeps it (AmbientTest.cs; control.rs) | AMB-29, AMB-40 | better, replaces it: a test can never stay on |
| A-32 | "Exit" in the tray stops capture and releases the lights until the next start | OfficeScreenPanel.inc:172; OfficePanelViews.inc:117 | "End the lights" (in tray menu, Lights menu, and Quick controls) stops capture and releases lights, screen, and awake until "Start the lights" or the next Windows sign-in (AmbientEnd.cs EndAsync, StartAsync; AmbientTray.cs AddTo) | AMB-10 | same |
| A-33 | Starts quietly in the tray at sign-in | OfficePanelViews.inc:117 | The helper starts the engine at sign-in, without a window (Agent.cs, AmbientEngine.Use) | AMB-10 | same |
| A-34 | A second start shows the window that is there | OfficeControl.cpp:946-964 | One engine at a time (life.rs `single`, `take`); Pathweft shows its open window | AMB-10 | same |
| A-35 | Global shortcut "Open Ambilight" | OfficeScreenPanel.inc:157; OfficeAmbience.cpp:1153 | Settings, Shortcuts, "Show the Lights page" (AmbientSettings.Lists.cs Shortcuts); it leads to the Lights page | AMB-17, AMB-29 | same |
| A-36 | Launcher script that opens the panel | OFFICE.md:127 | Starting Pathweft with the argument `?lights=page` shows the Lights page in the Pathweft window that is open (App.xaml.cs `PathArg`, `HandOff`; MainWindow.Routing.cs `LightsRequest`) | AMB-25 | same: an argument instead of a script; it is described nowhere for users |
| A-37 | Command line of the panel: `--state`, `--export-views` (all pages as pictures), `--allow-unavailable-source`, `--exercise-editor`, `--help`. The export, the editor exercise and the missing source also by environment (`OPENRGB_OFFICE_EXPORT`, `_EXERCISE_EDITOR`, `_ALLOW_UNAVAILABLE`); `--state` and `--help` only as arguments | OfficeControl.cpp:931-945, 770-841 | Pathweft.exe supports --lights-export, --lights-state, --allow-unavailable, --exercise-editor, and --lights-help, plus PATHWEFT_LIGHTS_* environment variables, writing page/dialog pictures and export.json (AmbientExport.cs Usage, Handles, Read, Run) | - | same |
| A-38 | The page asks each second, 200 ms on Topology and Preview, nothing while hidden or minimised | OfficePanelViews.inc:129; OfficeControl.cpp:630 | Each second; nothing while hidden or minimised (AmbientPage poll). For the light map see section 10 | AMB-25 | same |

## 5. Control page

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-39 | Status: ACTIVE, INACTIVE, PAUSED, STANDBY, RESTING | OfficeControl.cpp:599-600 | Lights tab, State: "On", "Off", "Off until ...", "Off in Settings", "Dark: " with one of eight reasons, "They wait for a picture", "Stopped", or which test runs (AmbientState.Doing) | AMB-37 | better, replaces it: says why |
| A-40 | Its tooltip: mode and error | OfficeControl.cpp:601 | Rows Picture and Capture in State (AmbientPage.State.cs ShowDoing) | AMB-37 | same: always seen |
| A-41 | Switch "Enable", default on | OfficePanelViews.inc:48 | Settings, "Lights follow the screen", default on (BuildOutput). On the Lights tab "Change" offers "Turn on" when it is off (LightsMenu) | AMB-06, AMB-29 | same |
| A-42 | FPS target 1 to 60, step 1, default 15, field and slider | OfficePanelViews.inc:49 | Settings, "Updates per second", 1 to 60, step 1, default 15, slider and typed value | AMB-38 | same |
| A-43 | "n Hz output clock", one decimal, and "n device updates" | OfficeControl.cpp:601 | State, Updates: "n a second, n sent", one decimal | AMB-37 | same |
| A-44 | Capture engine "Windows Graphics Capture" as the only choice, with a tooltip saying that a capture of the whole display would include floating windows | OfficePanelViews.inc:50 | Lights page, Colours and changes, and Settings: the line "Capture: Windows Graphics Capture" with the reason as its tooltip; there is nothing to choose. Help ("Lights: what they follow") says it too (AmbientSettings.Lists.cs BuildIdle) | AMB-12 | same: told instead of a list with one entry |
| A-45 | "Main display wallpaper / maximized app" | OfficePanelViews.inc:50 | State, Picture says which it is now: "player.exe, fullscreen", "player.exe, maximised", "The wallpaper" (AmbientStatus.Follows) | AMB-37 | better, replaces it: the present source instead of a rule |
| A-46 | Button "Source policy" that opens Help | OfficePanelViews.inc:50 | The Lights page header has a Help button ("What the lights follow, and how the pages work") that opens Help directly to the Lights topics (AmbientPage.cs; MainWindow.Ambient.cs OpenLights) | AMB-29 | same |
| A-47 | Algorithm: Mapped area mean, Fixed depth, Adaptive depth, 80th percentile, Dominant median colour; default mapped | OfficePanelViews.inc:51 | Settings, "Colour of a light": Average of the light's own area, Band of a fixed depth, Band that fits the picture, Bright parts, Main colour | AMB-13, AMB-38 | same: plainer names |
| A-48 | "Black bar detect", default off | OfficePanelViews.inc:51 | Settings, "Leave out black bars around a film", default off | AMB-13, AMB-38 | same |
| A-49 | Depth 0.1 to 50 %, step 0.1, default 10 | OfficePanelViews.inc:52 | First tab and Settings, "Depth of the band", same range, step and default; gray and read only while another way is chosen | AMB-38 | same |
| A-50 | Hint: percent of the screen's shorter side | OfficePanelViews.inc:52 | "Depth of the band" has the tooltip "In percent of the shorter side of the screen", also while it is only shown, and Help states it too (AmbientSettings.Lists.cs BuildSampling, Idle; Help/HelpRowsLights.cs) | AMB-38 | same |
| A-51 | Minimum and maximum depth 0.1 to 50 %, step 0.1, defaults 3 and 20 | OfficePanelViews.inc:53 | First tab and Settings, "Thinnest band" and "Deepest band", same; gray and read only while another way is chosen | AMB-38 | same |
| A-52 | Depth fields are greyed when the algorithm does not use them | OfficePanelViews.inc:69 | They stand gray, with their values and without a control, under the rows that count (AmbientSettings.Lists.cs Idle) | AMB-38 | same |
| A-53 | EMA alpha 0.05 to 1, step 0.01, default 0.35 | OfficePanelViews.inc:54 | First tab and Settings, "Share of the new picture", 5 to 100 %, step 1, default 35; gray and read only while changes are smoothed over a set time | AMB-38 | same: in percent |
| A-54 | Hint "Lower alpha = smoother" | OfficePanelViews.inc:54 | "Share of the new picture" (ema_alpha) has the tooltip "Less is smoother", also while it is only shown (AmbientSettings.Lists.cs BuildSmoothing, Idle) | AMB-38 | same |
| A-55 | Scene-cut 0 to 255, step 1, default 255, only in EMA mode | OfficePanelViews.inc:54, 69 | Settings, "Change at once from a step of", 0 to 255, step 1, "Never" at 255; in both ways of smoothing | AMB-38 | better, replaces it: not tied to one mode |
| A-56 | Saturation boost 0 to 2.5, step 0.05, default 1, "1.0 = original colours" | OfficePanelViews.inc:55 | Settings, "Colour strength", 0 to 250 %, step 5, default 100 % | AMB-38 | same: 100 % says it |
| A-57 | Fullscreen intensity 0 to 100 %, step 1, default 50 | OfficePanelViews.inc:57 | Settings, "Level in fullscreen programs", same | AMB-16, AMB-38 | same |
| A-58 | Line under it: "Applies to fullscreen apps on the main display", or the program with "App profile active" or "Default fullscreen intensity active" | OfficeControl.cpp:564-565 | Settings shows a tooltip on "Level in fullscreen programs" ("Counts for a fullscreen program on the main display that has no levels of its own") and a live line underneath naming the active fullscreen program and whether its own levels or this level count (AmbientSettings.cs BuildOutput) | AMB-37 | same |
| A-59 | Button "Lighting mixer", tooltip "Master and individual device intensity" | OfficePanelViews.inc:59 | The Brightness card on the Lights tab itself (AmbientPage.NewRow) | AMB-03 | better, replaces it: the sliders are on the page |
| A-60 | Devices card: each light with sign, switch and "n LEDs · m zones" | OfficeControl.cpp:685-687 | First tab, Brightness: each light with its sign, its switch, "n LEDs" and "n groups", also where it has one (AmbientPage.Front.cs ShowFollowing, ShowGroups). The cards on Devices have the LEDs and the groups by name too (AmbientDevicesTab.Card.cs) | AMB-44 | same |
| A-61 | "Topology" on a light | OfficeControl.cpp:688-689 | Devices tab, "Show on the map" | AMB-44 | same |
| A-62 | "Zones" unfolds the light's zones with a switch each and a way to the map | OfficeControl.cpp:688 | First tab: "n groups" beside a light, also "1 group", unfolds them, each with its switch and a button to its place in the light map (AmbientPage.Front.cs ShowGroups). The cards on Devices have the same (AmbientDevicesTab.Card.cs ShowGroups) | AMB-44 | same |
| A-63 | Tooltip "Disconnected · settings retained" and grey name | OfficeControl.cpp:686 | First tab: under "Not connected", with a gray name. Night levels and levels by program: a gray name and "Not connected" beside it, with the values kept to be set (AmbientSettings.Sections.cs Connected). Devices tab says it too | AMB-44 | same |
| A-64 | Hint: set the sampling regions in the topology editor, and which kinds of lights are supported | OfficePanelViews.inc:61 | Help, "Light map: choose lights and LEDs", "Devices and their own effects" and "Settings for the lights" | AMB-29 | same |
| A-65 | Folded "Advanced options" | OfficePanelViews.inc:63 | All rows are open in Settings and are found by its search | AMB-06, AMB-36 | same |
| A-66 | Smoothing: time-based, or EMA independent of the frame rate; default time | OfficePanelViews.inc:65 | Settings, "How changes are smoothed": Over a set time, By a share of each picture | AMB-14, AMB-38 | same |
| A-67 | Adaptation time 0 to 2000 ms, step 20, default 140 | OfficePanelViews.inc:65 | First tab and Settings, "Smooth changes", same; gray and read only while changes are smoothed by a share of each picture | AMB-38 | same |
| A-68 | Brightness baseline 0 to 2, step 0.05, default 1 | OfficePanelViews.inc:66 | Settings, "Brightness", 0 to 200 %, step 5 | AMB-38 | same: in percent |
| A-69 | Minimum luminance 0 to 255, step 1, default 0 | OfficePanelViews.inc:66 | Settings, "Never darker than (of 255)", same | AMB-38 | same |
| A-70 | "Follow main display brightness", default on | OfficePanelViews.inc:66 | Settings, "Dim with the display", default on | AMB-16, AMB-29 | same |
| A-71 | Its tooltip: reads the dimming applied to the main display, also by other programs; multiplies the baseline; never changes the display | OfficePanelViews.inc:66 | "Dim with the display" has the tooltip "The lights take the dimming of the main display, also when another program dims it. The display itself is never changed" (AmbientSettings.cs BuildOutput) | AMB-29 | same |
| A-72 | "Applied display factor: n.n%" | OfficeControl.cpp:593 | DisplaySay formats the applied display factor with one decimal ("Dims the lights to n.n%"), shown both on the Lights tab State card and directly under "Dim with the display" in Settings (AmbientState.cs DisplaySay; AmbientSettings.cs BuildOutput) | AMB-37 | same |
| A-73 | Behind it: "off", "following", "waiting for active display", "read unavailable; retaining last factor", "read unavailable; using baseline", tooltip with the error | OfficeControl.cpp:593-594 | DisplaySay distinguishes waiting for the display, retaining the last read factor with the error, and not dimming when never read with the error, and hides the line when off (AmbientState.cs DisplaySay; AmbientPage.State.cs ShowDoing) | AMB-37 | same |
| A-74 | Every number has a field with arrows that repeat while held; mouse wheel and Up/Down change it by a step | OfficeInputs.h:10-46; OfficeControl.cpp:507-517 | Every numeric field in Settings, Light map, Keep awake, Driver setup, and Effect dialog uses AmbientSteps.Beside with repeating Up/Down arrow buttons, Up/Down keys, and focused mouse-wheel stepping (AmbientSteps.cs Beside; AmbientSettings.cs Range) | AMB-38 | same |
| A-75 | The wheel moves the sliders | OfficeStyle.h:99-115 | AmbientSteps.Beside attaches mouse-wheel stepping to all sliders in Settings and to Blur and Grid steps on Light map (when focused), in addition to level sliders (AmbientSteps.cs Beside; AmbientMapTab.cs BuildSteps, BuildBlur,) | AMB-38 | same |
| A-76 | Sliders jump to the point that is clicked and can be dragged | OfficeStyle.h:99-115 | Same for all sliders (App.xaml, style Slider) | AMB-38 | same |

## 6. Dialog "Fullscreen app profiles"

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-77 | Button "Fullscreen app profiles..." opens a dialog | OfficePanelViews.inc:58; OfficeControl.cpp:474-478 | Settings, "Levels in fullscreen programs", open on the page (AmbientSettings.Lists.cs BuildPrograms) | AMB-29 | same |
| A-78 | Introduction: the usual levels return when the program leaves fullscreen on the main display | OfficeFullscreenProfilesEditor.h:62 | The "Program" row in "Levels in fullscreen programs" has the tooltip explaining that when it leaves fullscreen on the main display, the usual levels return (AmbientSettings.Lists.cs BuildPrograms) | AMB-29 | same |
| A-79 | Field for the program's name with "Add app", Enter works too | OfficeFullscreenProfilesEditor.h:63-64, 82 | "Add a program..." asks for the file's name; Enter works | AMB-29 | same |
| A-80 | "Browse..." for *.exe | OfficeFullscreenProfilesEditor.h:83 | "Browse..." | AMB-29 | same |
| A-81 | Message for a name that is none | OfficeFullscreenProfilesEditor.h:43 | "A program is named by its file, like player.exe." | AMB-29 | same |
| A-82 | List of the programs, a program that is there already is selected instead of added twice | OfficeFullscreenProfilesEditor.h:44-46, 67 | List "Program"; adding one that is there selects it (AddProgram) | AMB-29 | same |
| A-83 | "Remove profile" | OfficeFullscreenProfilesEditor.h:84 | "Remove" | AMB-29 | same |
| A-84 | For each light a tick and a level 0 to 100 %, step 1; without a tick the general level is shown | OfficeFullscreenProfilesEditor.h:69-76 | Each light row in "Levels in fullscreen programs" shows its checkbox, slider when ticked (0-100%, step 1), and the general fullscreen level right-aligned when unticked (AmbientSettings.Lists.cs BuildProgramRows) | AMB-16, AMB-29 | same |
| A-85 | A picture of each light in the row | OfficeFullscreenProfilesEditor.h:71 | Each light row in "Levels in fullscreen programs" displays the light's kind icon (Keyboard, Mouse, Light strip, Lamp) with tooltip (AmbientSettings.Lists.cs BuildProgramRows) | AMB-29 | same |
| A-86 | Hints: lights without a tick use the general level and its value; the level of all lights and of each light still count; a program is known by its file's name also after an update | OfficeFullscreenProfilesEditor.h:77 | Hints state that unticked lights use the general fullscreen level (and show its value), that all-lights and per-light levels still count, and that a program is known by its file name also after an update (AmbientSettings.Lists.cs BuildPrograms, BuildProgramRows) | AMB-29 | same |
| A-87 | "Use profiles" and "Cancel", then "Apply settings" | OfficeFullscreenProfilesEditor.h:78-80 | Fullscreen program profile edits go into the shared output draft and can be applied together with Save or dropped with Discard (AmbientSettings.Lists.cs BuildProgramRows, AddProgram) | AMB-07 | same |

## 7. Presets

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-88 | Balanced, Cinema, Gaming, Calm and Reset with their values | OfficePanelViews.inc:62; OfficeControl.cpp:523-532 | Settings, "Ready-made values": Balanced, Cinema, Gaming, Calm, Standard with the same values (AmbientSettings.Lists.cs ReadyMade, Standard) | AMB-38 | same |
| A-89 | "Reset" also puts the fullscreen level back to 50 % | OfficeControl.cpp:529 | Choosing "Standard" in Ready-made values also resets fullscreen_intensity to 50% (AmbientSettings.Lists.cs ReadyMadeValues) | AMB-38 | same |
| A-90 | A preset fills the fields and counts after "Apply settings" | OfficeControl.cpp:523-532 | Ready-made presets fill the output draft fields and only take effect when Save is pressed, so they can be inspected and discarded (AmbientSettings.Lists.cs BuildReadyMade) | AMB-38 | same |

## 8. Standby effects

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-91 | Hold last image, Slow fade, Dim glow, Pulse, Rotating colours, Aurora, Ember, Off; default Hold | OfficePanelViews.inc:67 | Settings, "Standby effect": Keep the last colours, Fade out, Dim glow, Pulse, Turning colours, Aurora, Ember, Off | AMB-14, AMB-38 | same |
| A-92 | Standby brightness 0 to 1, step 0.01, default 0.15 | OfficePanelViews.inc:67 | "Its brightness", 0 to 100 %, step 1, default 15 | AMB-38 | same: in percent |
| A-93 | Hint "Lock or display sleep always turns the lights off. Unlock or wake resumes capture." | OfficePanelViews.inc:67 | Help ("Lights: what they follow") states "Locking the PC, sleep and a display that is off always turn the lights off; they come back with the screen" (Help/HelpRowsLights.cs) | AMB-15 | same |
| A-94 | "Test standby" for every effect | OfficePanelViews.inc:68 | "Show it on the lights" is always visible for all eight standby effects (including "Keep the last colours" and "Off"), enabled once standby changes are saved (AmbientSettings.Lists.cs BuildStandby) | AMB-38 | same |
| A-95 | "Stop test / return to ambience", only usable in a test | OfficeControl.cpp:617 | "Stop showing it" at the same button; "Stop the test" in State, only there in a test | AMB-29, AMB-37 | same |
| A-96 | "Ambience running", "Temporary test active", "Lights resting · resumes automatically", "Lights resting · waiting for activity" | OfficeControl.cpp:602 | "On", "They show the standby effect" or another test, "Dark: ..." with the reason, "Dark: nobody has touched the PC since it woke up" (AmbientState.Doing) | AMB-37 | same |

## 9. Settings page

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-97 | "Integrated OpenRGB engine" with a sentence on how it runs | OfficePanelViews.inc:112 | Settings, Ambient lights: the switch for Pathweft's engine with its explanation, the change over and back (AmbientSwitch.cs); Help, "Lights that follow the screen" | AMB-10, AMB-32 | same |
| A-98 | "Settings and logs": the folder's path | OfficePanelViews.inc:113 | Settings -> Lights -> "Files of the light program" displays the actual settings folder of whichever light program answers (Pathweft or OpenRGB) with Open and "Open the logs" buttons (AmbientSettings.Lists.cs BuildFiles, ShowFolderAsync; AmbientPlace.cs FolderAsync) | AMB-34, AMB-37 | same |
| A-99 | Connection words and "Check engine" | OfficePanelViews.inc:114 | Asked each second by itself, the answer is in State (AmbientPage poll) | AMB-37 | better, replaces it: always up to date |
| A-100 | "Reduce interface motion", default off; "Could not save panel preferences" when that fails | OfficePanelViews.inc:116; OfficeControl.cpp:481 | AmbientSundial checks Motion.On (which follows Pathweft's Animations setting), and Pathweft settings write errors are reported in words via AmbientPlace.Keep (AmbientSundial.cs Show; AmbientPlace.cs Keep) | - | same |
| A-101 | Hint on sign-in and Exit | OfficePanelViews.inc:117 | Help, "Lights that follow the screen" | AMB-10 | same |
| A-102 | "Recover / resume lighting" | OfficePanelViews.inc:117-118; OfficeAmbience.cpp:929-937 | State, "Start again", tooltip "Look for the picture and the lights anew" | AMB-37 | same |
| A-103 | "Pause / resume output" | OfficePanelViews.inc:117; OfficeAmbience.cpp:938 | Lights tab, State, Lights, the switch or "Change"; also the tile in quick controls | AMB-04 | same |
| A-104 | "Open logs" | OfficePanelViews.inc:117 | State, "Open the log"; "There is no log yet." without one | AMB-37 | same |
| A-105 | About: name, version, one sentence | OfficePanelViews.inc:119 | Settings, About, and Help | - | same |
| A-106 | About: credit for the interface and the animations, by EDAmbilight | OfficePanelViews.inc:119 | SettingsWindow About credits EDAmbilight 1.2.0 by Stefano Indraccolo (MIT license) with a link, alongside the Animations landing page (SettingsWindow.xaml; vendor/EDAmbilight/index.html) | AMB-41 | same |

## 10. Preview page

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-107 | "Live capture": the picture the lights follow, 640 px wide | OfficePanelViews.inc:123; OfficeAmbience.cpp:456 | Light map, the picture behind the areas, 640 px wide (sample.rs `PREVIEW`) | AMB-26, AMB-40 | same: one picture for map and preview |
| A-108 | Switch "Show actual LED output", default on: colours of all lights over the picture, or the bare picture | OfficePanelViews.inc:123; OfficeControl.cpp:386-401 | First tab, the picture: the switch "LEDs", on at first, shows or hides the lights over it; the picture goes on and the light map is not changed (AmbientPage.Front.cs, AmbientMapCanvas.cs IsShown). The light map has "Colours" and "Nothing" for itself | AMB-40 | same |
| A-109 | Spatial blur 0 to 10 %, step 0.1, shown in the picture before it is applied | OfficePanelViews.inc:123 | Blur (0-10%, step 0.1) writes into the output draft (not saved until Save) and sends preview_blur in snapshot requests so the preview shows draft blur live before Save (AmbientMapTab.cs BuildBlur, ReadAsync) | AMB-38, AMB-40 | same |
| A-110 | The picture is new five times a second | OfficePanelViews.inc:129 | Light map polls the preview image every 200 ms (five times a second) (AmbientMapTab.cs poll) | AMB-40 | same |
| A-111 | "Waiting for the main display source" | OfficeControl.cpp:395 | State, "They wait for a picture"; an empty picture in the map | AMB-37 | same |
| A-112 | "Lighting is disabled; live capture is stopped" | OfficeAmbience.cpp:874 | "There is no picture while the lights are dark" (control.rs) | AMB-40 | same |
| A-113 | "Open animation playground" | OfficePanelViews.inc:123 | Light map, "Animations" (AmbientMapTab.OpenAnimations) | AMB-41 | same |
| A-114 | "The packaged animation preview is missing." | OfficePanelViews.inc:123 | "The page could not be opened: ..." with Windows' reason | AMB-41 | same |
| A-115 | Hints: the picture shows the draft, the overlay the real output | OfficePanelViews.inc:123 | Help, "Light map: the picture" | AMB-29 | same |

## 11. Diagnostics and log

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-116 | All state values as text, to select | OfficePanelViews.inc:124; OfficeControl.cpp:603 | State, Details: one line for each value, stays still while something is marked, with "Copy" | AMB-37 | better, replaces it: easier to read, and one click to copy |
| A-117 | "Recover capture" | OfficePanelViews.inc:124 | State, "Start again" | AMB-37 | same |
| A-118 | Mode, rest reason, source number, capture paused, active and closing, wallpaper picture, fullscreen program and profile, muted, display factor and its error, frames in and changed, passes, time on the graphics card, frames out, rate, device updates, valid frame, error, log error, devices, LEDs, online, awake, screen | OfficeAmbience.cpp:1496-1522 | The same values (engine.rs `report`, control.rs `status`), and the source's program and the search for lights besides | AMB-37 | same |
| A-119 | Also: input desktop, captured display and its bounds, name of the display whose brightness is read and whether it was read yet, source window, skipped frames, LED writes, age of the picture, delay from picture to lights, time to send, first picture after a change of source, load time and error of the wallpaper picture, state of the wait for input, thread, time of the report | OfficeAmbience.cpp:1498-1521 | All of these are in the engine's report, readable under State, Details, and in the status file (engine.rs report) | AMB-37 | same |
| A-120 | Status file `office-ambience-status.json`, written when the state changes | OfficeAmbience.cpp:1533-1545; OFFICE.md:98-104 | Own engine writes lights-status.json atomically on non-volatile state changes (at most once per second, and forced on shutdown) (control/state.rs STATUS_FILE, Checkpoint::maybe_write) | AMB-34 | same |
| A-121 | Log of 8 files of 4 MiB each | OFFICE.md:112-114 | 8 files of 4 MiB each (log.rs) | AMB-34 | same |
| A-122 | A line on its health every 10 seconds | OfficeAmbience.cpp:1494 | Health log cadence is 10 seconds (state::HEALTH) and runs from control.rs tick even while the lights rest (control/state.rs HEALTH; control.rs) | AMB-34 | same |
| A-123 | Events with old and new source, its program, process and window class, thread; capture steps from create to release; the value of a changed level; awake starting and ending; the first wallpaper picture sent | OfficeAmbience.cpp:896-974, 1308, 1340, 1482; OFFICE.md:106-111 | Logs now record source_switch_begin/complete with pid/process/class, capture_item/pool/start/resize/release steps, intensity values, awake_transition, wallpaper_image_submitted, and tid on every log line (engine.rs,; capture.rs; control.rs,,; log.rs) | AMB-34 | same |
| A-124 | No window titles and no pictures in the log | OFFICE.md:109-112 | Same, and no addresses or keys (log.rs) | AMB-34 | same |
| A-125 | An error of the log itself is shown | OFFICE.md:116 | State, row Log | AMB-37 | same |

## 12. Help page

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-126 | What the lights follow: always Windows' main display; the wallpaper behind floating windows; a maximised or fullscreen program there comes first; other displays never take over; a change of the main display or undocking is followed by itself; the map stays | OfficePanelViews.inc:125 | Help ("Lights: what they follow") documents the full source policy: main display, wallpaper behind floating windows, maximised/fullscreen priority, other displays ignored, main display/undock changes followed, and map preserved (Help/HelpRowsLights.cs) | AMB-12, AMB-29 | same |
| A-127 | How to select, move, resize, turn, zoom and undo in the map | OfficePanelViews.inc:125 | Help, two rows "Light map: ..."; details in list B | AMB-29 | same |
| A-128 | Saving, devices and what to do when something fails | OfficePanelViews.inc:125 | Help, "Lights: levels and state", "Devices and their own effects" | AMB-29 | same |
| A-129 | Button "Open topology editor" | OfficePanelViews.inc:125 | HelpWindow renders action buttons for Lights topics (via HelpRowsLights.Pages), including "Open the light map" for "Lights: what they follow" and "Light map: choose lights and LEDs" (Help/HelpRowsLights.cs Pages; HelpWindow.xaml.cs Show, Leading) | AMB-29 | same |

## 13. Tray icon and its menu

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-130 | Its own icon beside the clock | OfficePanelViews.inc:144-146 | Pathweft's icon, that of its window or of the helper; or the readout in the taskbar (Chrome.cs ApplyTray; Thermals/ThermalsHost.cs ShowTray) | AMB-30 | better, replaces it: one icon for everything |
| A-131 | A click opens the sliders | OfficePanelViews.inc:145 | Settings offers "Quick controls open with the levels of the lights" so a single click on the tray icon opens directly to the light level sliders (AmbientSettings.Lists.cs BuildFiles; Thermals/QuickControlsWindow.Levels.cs OpenWithLevels) | AMB-30 | same |
| A-132 | The same click that closes the panel does not open it again (300 ms) | OfficeLightController.h:179 | Same (Thermals/QuickControlsWindow.cs) | AMB-30 | same |
| A-133 | A double click opens the light panel | OfficePanelViews.inc:145 | Settings offers "A double click on Pathweft's icon opens the Lights page" (supported on both the main window tray icon and the thermals tray icon) (AmbientSettings.Lists.cs BuildFiles; Chrome.cs; Thermals/ThermalsHost.cs) | AMB-30 | same |
| A-134 | Tooltip: "Lighting: enabled / disabled", "Screen: n K · n% · enabled / disabled / paused" | OfficeScreenPanel.inc:105 | AmbientTray.Tip updates the tray tooltip with "Lights: on, n% / ..." and "Warm screen: on, n K, n% / ..." (or "Lights: ended") (AmbientTray.cs Attach, Tip) | AMB-30 | same |
| A-135 | "Open" shows the light panel | OfficeScreenPanel.inc:164 | AmbientTray.AddTo adds a "Lights" entry directly to the tray context menu that opens the Lights page (AmbientTray.cs AddTo) | AMB-30, AMB-48 | same |
| A-136 | "Enable lighting", only while they are off | OfficeScreenPanel.inc:76, 166 | Quick controls, tile "Ambient lights": click, or "On" under the arrow | AMB-30 | better, replaces it: a tile that shows the state |
| A-137 | "Disable lighting": until enabled again, until sunrise, 1, 5, 15, 30 minutes, 1, 3, 6, 12 hours, 1 day | OfficeScreenPanel.inc:167-171 | Same choices under the arrow, and in "Change" on the Lights tab (AmbientPage.PauseMinutes) | AMB-30, AMB-48 | better, replaces it: also changed into another time while off |
| A-138 | "Enable screen adjustments" and "Disable screen adjustments" with the same times | OfficeScreenPanel.inc:166-172 | Tile "Warm screen" with the same choices, and Warmer, Cooler, Brighter, Dimmer besides | AMB-30 | better, replaces it: more in the same place |
| A-139 | Awake: Automatic for maximised and fullscreen programs | OfficeAwakePanel.inc:37 | Tile "Keep awake", "Automatic, by maximised programs"; Lights tab and Settings too | AMB-18, AMB-30 | same |
| A-140 | Awake: on interval, with the times from the settings | OfficeAwakePanel.inc:16-21, 38 | "For ..." with the same times; the list can be changed in Settings | AMB-18, AMB-29 | same |
| A-141 | Awake: until a date and time | OfficeAwakePanel.inc:39 | "Until" with a field in quick controls; "Until a time or a date..." on the Lights tab and in Settings | AMB-43 | same |
| A-142 | Its dialog: field with a calendar, "ddd dd MMM yyyy HH:mm", not before now, begins with the present end or in an hour, stays open when refused | OfficeAwakePanel.inc:25-33 | AmbientWhen provides a weekday+date calendar button ("ddd d MMM yyyy") with past days disabled, a stepped time field, starts with the current expiration or +1 hour, and keeps the dialog open with the reason on invalid or past times and when the light program refuses the time, from the page, Settings and both tray menus (AmbientWhen.cs Ask, Build) | AMB-43 | same |
| A-143 | Awake: indefinitely; Off, using the power plan | OfficeAwakePanel.inc:40-41 | "Always" and "Off" | AMB-30 | same |
| A-144 | Awake: "Keep screen on", fixed on in Automatic, not there for Off | OfficeAwakePanel.inc:15, 43 | "Keep the screen on too" is always shown in the Awake menu, Settings, and Quick controls: checked and disabled in Automatic, disabled in Off, and toggleable otherwise (AmbientPage.cs AwakeMenu; AmbientSettings.cs BuildAwake; Thermals/QuickControlsModel.Ambient.cs) | AMB-30 | same |
| A-145 | Line with what is kept on: until when, automatic, power plan, PC only, PC and screen | OfficeAwakePanel.inc:23 | The state above the choices, on the Lights tab, and as the last line of Keep awake in both tray menus (AmbientState.AwakeSay; AmbientMenus.AwakeTold) | AMB-43 | same |
| A-146 | The same line shows an error of Awake | OfficeAwakePanel.inc:22-23 | Quick controls displays Awake.Error on the Keep awake tile and in its expanded choices header (Says), and the last line of Keep awake in both tray menus shows it in place of the state (Thermals/QuickControlsModel.Ambient.cs; AmbientMenus.AwakeTold) | AMB-30, AMB-43 | same |
| A-147 | A refused change opens a message box | OfficeAwakePanel.inc:7 | The sentence stays in quick controls or under the page (QuickControlsWindow.Levels.cs Say) | AMB-07 | better, replaces it: nothing to click away |
| A-148 | Exit | OfficeScreenPanel.inc:172 | "End the lights" in the tray menu stops capture and releases lights until "Start the lights" or the next sign-in (as A-32) (AmbientTray.cs AddTo; AmbientEnd.cs EndAsync) | AMB-10 | same |
| A-149 | Icons at the entries, themed menu | OfficeScreenPanel.inc:173-178 | Tiles with a sign each; the menu has Pathweft's look | AMB-30 | same |

## 14. Lighting mixer

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-150 | "All lights" and one row for each connected light, 0 to 100, step 1, page 10 | OfficeLightController.h:86-97, 202, 213-223 | Quick controls, tile "Ambient lights", and the Brightness card on the Lights tab; same steps (QuickControlsWindow.Levels.cs LevelRow; AmbientPage.NewRow) | AMB-03, AMB-30 | same |
| A-151 | Click to a point, drag, wheel by 2 | OfficeLightController.h:40-62 | Same in both places | AMB-48 | same |
| A-152 | The number beside the slider | OfficeLightController.h:92 | Percent; can also be typed on the Lights tab | AMB-03, AMB-48 | same |
| A-153 | Click on the picture: to 0 and back to the level before, 100 when there was none | OfficeLightController.h:94-95 | Click on the sign: same, the tooltip says where it goes back to | AMB-03, AMB-48 | same |
| A-154 | A picture of its own for each light | OfficeLightController.h:90; OfficeDeviceIcons.h | Each light row in Quick controls (and on the Lights tab) shows its device kind icon (Keyboard, Mouse, Light strip, Lamp) with tooltip (Thermals/QuickControlsModel.Ambient.cs; Thermals/QuickControlsWindow.Levels.cs LevelRow; AmbientPage.cs ShowState) | AMB-48 | same |
| A-155 | Long names are cut, the tooltip has all | OfficeLightController.h:89 | Same | AMB-48 | same |
| A-156 | One change at a time, only the newest value is sent | OfficeLightController.h:98-109 | Same (SendLevelsAsync in both) | AMB-07 | same |
| A-157 | After a refusal the slider goes back and the reason is shown | OfficeLightController.h:106 | Same | AMB-07 | same |
| A-158 | Lights that are not connected are hidden and keep their level | OfficeLightController.h:219-222 | Same (AmbientPage.ShowState; QuickControlsModel.Ambient.cs) | AMB-03 | same |
| A-159 | Unusable until the first state has come | OfficeLightController.h:181 | The tile is there only once the light program has answered, and marked when it stops answering | AMB-30 | same |
| A-160 | Pin "Keep open", then also above other windows | OfficeLightController.h:200, 208 | Pin "Keep open"; the panel is always above others (QuickControlsWindow.Levels.cs Pin) | AMB-48 | same |
| A-161 | "Collapse / expand devices" leaves only All lights | OfficeLightController.h:201, 209 | Quick controls has an "Only all lights" / "Show each light" fold toggle (persisted) that collapses individual light sliders leaving only All lights (Thermals/QuickControlsWindow.Levels.cs AddLevels) | AMB-48 | same |
| A-162 | "Open Office Ambilight" at the foot | OfficeLightController.h:206-207 | "Open the page in Pathweft" in the heading of the tile's choices | AMB-48 | same |
| A-163 | Esc or a click elsewhere closes it | OfficeLightController.h:174-175 | When Quick controls opens directly to the light levels (LightsLevels enabled), Esc closes it immediately and Back leads to the tiles (Thermals/QuickControlsWindow.Levels.cs,; Help/HelpRowsLights.cs) | AMB-30 | same |
| A-164 | Opens above the icon, grows upwards, scrolls when there are more lights than fit | OfficeLightController.h:120-136 | Same place; the choices scroll above 300 px (QuickControlsWindow.cs) | AMB-30 | same: scrolls sooner |
| A-165 | See-through background; plain when Windows' transparency is off or high contrast is on | OfficeLightController.h:142-156; OfficeFlyoutMaterial.h:24-33 | FlyoutChrome checks both SystemParameters.HighContrast and Windows' EnableTransparency registry key, falling back to a plain opaque background when transparency is off or high contrast is on (Thermals/FlyoutChrome.cs,) | AMB-30 | same |
