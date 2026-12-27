# List A: page, settings, tray, mixer, standby, animations, log

What was found before the open rows were built. What became of each open row is in [AMBILIGHT-PARITY.md](../AMBILIGHT-PARITY.md), "Open rows".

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
| A-7 | Header words "Connecting to OpenRGB..." and then "Connected" in green, tooltip "Native OpenRGB owner" | OfficeControl.cpp:421, 542 | While it answers the page shows its state, "On" or why not (AmbientState.Doing). That there is a connection, and which of the two light programs answers, is not said on the page; which one is chosen is seen in Settings (AmbientSwitch.cs) | AMB-37 | differs: no word for "connected", and the page does not name the light program |
| A-8 | "Connection needs attention" in orange, tooltip with the error | OfficeControl.cpp:538 | The message line under the cards of the Lights tab: the refusal, the reason it cannot be reached, or "The light program is not running." (AmbientPage.ShowState) | AMB-05, AMB-07 | same: the text itself instead of a tooltip |
| A-9 | Icon button "Capture diagnostics" in the header of every page | OfficePanelViews.inc:40 | Lights tab, State, Details (AmbientPage.State.cs BuildState) | AMB-37 | same: on the first tab |
| A-10 | Emblem with slowly moving rings in the status card and on the connection page | OfficePanelViews.inc:48, 128; OfficeStyle.h:138-140 | No emblem on the page | - | differs: decoration only, it tells nothing |

## 2. Footer: draft, saving, reloading

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-11 | "Saved" or "Unsaved changes" on Control, Topology and Preview | OfficePanelViews.inc:129; OfficeControl.cpp:473, 586 | Settings count at once, so nothing is left unsaved. The light map has a draft: Save and Discard stand in the page's heading only while there is one (AmbientMapTab.Drafts) | AMB-07, AMB-26 | differs: only the map tells of unsaved changes, because nothing else has a draft |
| A-12 | "Apply settings" for all changed values together | OfficePanelViews.inc:44; OfficeControl.cpp:757-768 | Each change is sent by itself, a slider 350 ms after it rests (AmbientSettings.Later, Send) | AMB-07, AMB-29 | differs: values cannot be put together and then applied, or dropped, as one change |
| A-13 | Values and presets can be tried in the fields and dropped again with "Reload saved map" | OfficePanelViews.inc:24, 132 | For the light map Discard. For the values in Settings there is no way back to the values before (searched AmbientSettings*.cs, AmbientClient.cs) | AMB-29, AMB-38 | differs: changed values, and above all ready-made ones, overwrite the old ones for good |
| A-14 | "Save topology" | OfficePanelViews.inc:129 | "Save" on Light map (AmbientMapTab.cs) | AMB-26 | same |
| A-15 | The save button works only with changes and a connection | OfficeControl.cpp:473 | Save is there only with a draft; a refusal is said under the map (AmbientMapTab ShowMessage) | AMB-26 | differs: Save can be pressed without a connection |
| A-16 | Question "Discard unsaved mapping changes?" before reloading | OfficePanelViews.inc:24, 132 | No question; Ctrl+Z brings a discarded draft back (AmbientMap.Discard, undo) | AMB-39 | differs: no question where Undo cannot bring the draft back |
| A-17 | "Settings changed in another panel. Reload before saving" | OfficeAmbience.cpp:952 | One value: read again and sent once more by itself (AmbientClient save path). Map: "The light map was changed elsewhere...", the draft stays | AMB-07, AMB-26 | differs: a change of the same value elsewhere is overwritten by the second try, without a word |
| A-18 | "The private config was edited externally; restart the owner to reload it" | OfficeAmbience.cpp:982 | "The settings file was changed by another program; start the ambient lights again to use it" (store.rs `set`) | AMB-11 | same |
| A-19 | "Could not save settings; the active map is unchanged" | OfficeAmbience.cpp:984 | Stored first; when that fails nothing changes and the error is shown (store.rs `set`, control.rs) | AMB-11 | same |
| A-20 | Values out of range are refused with a sentence | OfficeProcessing.h:22-46; OfficeAmbience.cpp:853-862 | The controls cannot leave the range (AmbientSettings.Range); the engine checks too (config.rs) | AMB-11 | same |
| A-21 | "Adaptive minimum exceeds maximum depth" | OfficeProcessing.h:33 | The other value moves along (AmbientSettings.Lists.cs BuildSampling) | AMB-38 | better, replaces it: no refusal |
| A-22 | A draft stays while the window is hidden or a page is changed | OfficeControl.cpp:916 | The map's draft stays over tabs, over leaving the page and while Pathweft is hidden (AmbientPage.State.cs, IAmbientDraft) | AMB-26, AMB-44 | differs: only the map has a draft that stays |

## 3. Connection page

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-23 | "Connecting to OpenRGB", "Establishing the local lighting connection..." with a progress bar | OfficePanelViews.inc:23, 128 | No page for it: the bulb and the page are filled by the first answer (AmbientPage.Open). An engine that is just starting looks like one that does not run | AMB-05 | differs: "starting" is not told from "not running" |
| A-24 | "Connection unavailable" with the reason | OfficeControl.cpp:538 | "The light program is not running." or the reason, in the message line (AmbientPage.ShowState) | AMB-05 | same |
| A-25 | Reasons: owner not started, incompatible endpoint, invalid record, disconnected ("Your unsaved map is retained."), not connected | OfficeControl.cpp:102, 129-139 | Not running, not answering, or a sentence for the error (AmbientClient.cs); a draft of the map stays | AMB-01, AMB-05 | differs: a record that is wrong or of another version looks like a program that does not run |
| A-26 | Button "Reconnect" | OfficePanelViews.inc:128 | Asked again each second by itself (AmbientPage poll); the helper starts a crashed engine again after 1, 5, 15 and 60 seconds (AmbientEngine.WatchAsync) | AMB-10 | better, replaces it: nobody has to press it |
| A-27 | "Continue to settings" without a connection | OfficePanelViews.inc:128 | The page's Settings button always works; Ambient lights can be switched there without an engine (AmbientSwitch.cs). The values themselves are hidden until an engine answers, as they were useless in the old one | AMB-06 | same |

## 4. Closing, start, shortcut and command line

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-28 | Closing the window hides it in the tray and the lights go on | OfficeControl.cpp:916 | Lights never depend on the window: the engine is a program of its own started by the helper (AmbientEngine.cs). Closing hides Pathweft or ends its window, as chosen in Settings | AMB-10 | better, replaces it: the lights also survive a crash or an end of the window |
| A-29 | Switch "Keep lighting running when closing the window", default on; when off, closing ends the lights | OfficePanelViews.inc:115; OfficeControl.cpp:916-919 | No such choice (searched AmbientSettings*.cs, AmbientSwitch.cs, SettingsWindow.xaml, Agent.cs, MainWindow.xaml.cs). The lights go on until they are switched off | AMB-10 | missing |
| A-30 | "Unsaved settings / Close without saving your changes?" when the window really closes | OfficeControl.cpp:917 | None: a draft of the light map is lost without a word when Pathweft quits, or closes without its tray icon (MainWindow.xaml.cs Closing) | AMB-26 | differs: no question |
| A-31 | Closing ends a running test | OfficeControl.cpp:918 | A test ends when its view is left, minimised or closed, and by itself when nobody keeps it (AmbientTest.cs; control.rs) | AMB-29, AMB-40 | better, replaces it: a test can never stay on |
| A-32 | "Exit" in the tray stops capture and releases the lights until the next start | OfficeScreenPanel.inc:172; OfficePanelViews.inc:117 | Pathweft's Quit leaves the lights on (Chrome.cs Quit). Ending them is Settings, "Ambient lights" off, which also holds after the next sign-in; "Off until turned on again" keeps the engine running | AMB-10 | differs: no way to end the lights only until the next sign-in |
| A-33 | Starts quietly in the tray at sign-in | OfficePanelViews.inc:117 | The helper starts the engine at sign-in, without a window (Agent.cs, AmbientEngine.Use) | AMB-10 | same |
| A-34 | A second start shows the window that is there | OfficeControl.cpp:946-964 | One engine at a time (life.rs `single`, `take`); Pathweft shows its open window | AMB-10 | same |
| A-35 | Global shortcut "Open Ambilight" | OfficeScreenPanel.inc:157; OfficeAmbience.cpp:1153 | Settings, Shortcuts, "Show the Lights page" (AmbientSettings.Lists.cs Shortcuts); it leads to the Lights page | AMB-17, AMB-29 | same |
| A-36 | Launcher script that opens the panel | OFFICE.md:127 | Starting Pathweft with the argument `?lights=page` shows the Lights page in the Pathweft window that is open (App.xaml.cs `PathArg`, `HandOff`; MainWindow.Routing.cs `LightsRequest`) | AMB-25 | same: an argument instead of a script; it is described nowhere for users |
| A-37 | Command line of the panel: `--state`, `--export-views` (all pages as pictures), `--allow-unavailable-source`, `--exercise-editor`, `--help`. The export, the editor exercise and the missing source also by environment (`OPENRGB_OFFICE_EXPORT`, `_EXERCISE_EDITOR`, `_ALLOW_UNAVAILABLE`); `--state` and `--help` only as arguments | OfficeControl.cpp:931-945, 770-841 | The engine knows `--folder`, `--there` and `--import` (main.rs). Pictures of pages exist only in debug checks | - | missing: a tool for testing the old panel |
| A-38 | The page asks each second, 200 ms on Topology and Preview, nothing while hidden or minimised | OfficePanelViews.inc:129; OfficeControl.cpp:630 | Each second; nothing while hidden or minimised (AmbientPage poll). For the light map see section 10 | AMB-25 | same |

## 5. Control page

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-39 | Status: ACTIVE, INACTIVE, PAUSED, STANDBY, RESTING | OfficeControl.cpp:599-600 | Lights tab, State: "On", "Off", "Off until ...", "Off in Settings", "Dark: " with one of eight reasons, "They wait for a picture", "Stopped", or which test runs (AmbientState.Doing) | AMB-37 | better, replaces it: says why |
| A-40 | Its tooltip: mode and error | OfficeControl.cpp:601 | Rows Picture and Capture in State (AmbientPage.State.cs ShowDoing) | AMB-37 | same: always seen |
| A-41 | Switch "Enable", default on | OfficePanelViews.inc:48 | Settings, "Lights follow the screen", default on (BuildOutput). On the Lights tab "Change" offers "Turn on" when it is off (LightsMenu) | AMB-06, AMB-29 | same |
| A-42 | FPS target 1 to 60, step 1, default 15, field and slider | OfficePanelViews.inc:49 | Settings, "Updates per second", 1 to 60, step 1, default 15, slider and typed value | AMB-38 | same |
| A-43 | "n Hz output clock", one decimal, and "n device updates" | OfficeControl.cpp:601 | State, Updates: "n a second, n sent", one decimal | AMB-37 | same |
| A-44 | Capture engine "Windows Graphics Capture" as the only choice, with a tooltip saying that a capture of the whole display would include floating windows | OfficePanelViews.inc:50 | The engine captures the same way (capture.rs), but the method and the reason are said nowhere (searched Ambient, Help, Settings) | AMB-12 | missing: the information, not the function |
| A-45 | "Main display wallpaper / maximized app" | OfficePanelViews.inc:50 | State, Picture says which it is now: "player.exe, fullscreen", "player.exe, maximised", "The wallpaper" (AmbientStatus.Follows) | AMB-37 | better, replaces it: the present source instead of a rule |
| A-46 | Button "Source policy" that opens Help | OfficePanelViews.inc:50 | No link from the page or Settings to Help (searched Ambient) | AMB-29 | missing |
| A-47 | Algorithm: Mapped area mean, Fixed depth, Adaptive depth, 80th percentile, Dominant median colour; default mapped | OfficePanelViews.inc:51 | Settings, "Colour of a light": Average of the light's own area, Band of a fixed depth, Band that fits the picture, Bright parts, Main colour | AMB-13, AMB-38 | same: plainer names |
| A-48 | "Black bar detect", default off | OfficePanelViews.inc:51 | Settings, "Leave out black bars around a film", default off | AMB-13, AMB-38 | same |
| A-49 | Depth 0.1 to 50 %, step 0.1, default 10 | OfficePanelViews.inc:52 | Settings, "Depth of the band", same range, step and default | AMB-38 | same |
| A-50 | Hint: percent of the screen's shorter side | OfficePanelViews.inc:52 | Not said (searched ToolTip and texts in AmbientSettings*.cs, HelpRowsLights.cs) | AMB-38 | missing |
| A-51 | Minimum and maximum depth 0.1 to 50 %, step 0.1, defaults 3 and 20 | OfficePanelViews.inc:53 | Settings, "Thinnest band" and "Deepest band", same | AMB-38 | same |
| A-52 | Depth fields are greyed when the algorithm does not use them | OfficePanelViews.inc:69 | They are hidden then (AmbientSettings Only) | AMB-38 | same |
| A-53 | EMA alpha 0.05 to 1, step 0.01, default 0.35 | OfficePanelViews.inc:54 | Settings, "Share of the new picture", 5 to 100 %, step 1, default 35 | AMB-38 | same: in percent |
| A-54 | Hint "Lower alpha = smoother" | OfficePanelViews.inc:54 | Not said (searched as above) | AMB-38 | missing |
| A-55 | Scene-cut 0 to 255, step 1, default 255, only in EMA mode | OfficePanelViews.inc:54, 69 | Settings, "Change at once from a step of", 0 to 255, step 1, "Never" at 255; in both ways of smoothing | AMB-38 | better, replaces it: not tied to one mode |
| A-56 | Saturation boost 0 to 2.5, step 0.05, default 1, "1.0 = original colours" | OfficePanelViews.inc:55 | Settings, "Colour strength", 0 to 250 %, step 5, default 100 % | AMB-38 | same: 100 % says it |
| A-57 | Fullscreen intensity 0 to 100 %, step 1, default 50 | OfficePanelViews.inc:57 | Settings, "Level in fullscreen programs", same | AMB-16, AMB-38 | same |
| A-58 | Line under it: "Applies to fullscreen apps on the main display", or the program with "App profile active" or "Default fullscreen intensity active" | OfficeControl.cpp:564-565 | Lights tab, State, Picture: "player.exe, fullscreen", with ", with levels of its own" when it has some (AmbientStatus.Follows). Nothing beside the level in Settings | AMB-37 | differs: not beside the level; that the general level counts now, and for the main display only, is not said |
| A-59 | Button "Lighting mixer", tooltip "Master and individual device intensity" | OfficePanelViews.inc:59 | The Brightness card on the Lights tab itself (AmbientPage.NewRow) | AMB-03 | better, replaces it: the sliders are on the page |
| A-60 | Devices card: each light with sign, switch and "n LEDs · m zones" | OfficeControl.cpp:685-687 | Devices tab, a card for each light with sign, "Follows the screen", LEDs and groups (AmbientDevicesTab.Card.cs) | AMB-44 | differs: as B-53; the number of zones is not said |
| A-61 | "Topology" on a light | OfficeControl.cpp:688-689 | Devices tab, "Show on the map" | AMB-44 | same |
| A-62 | "Zones" unfolds the light's zones with a switch each and a way to the map | OfficeControl.cpp:688 | Devices tab, the groups with a switch each; Light map's list for the place of one group | AMB-44 | differs: as B-5 |
| A-63 | Tooltip "Disconnected · settings retained" and grey name | OfficeControl.cpp:686 | Devices tab says that it is not connected; its place and level are kept | AMB-44 | same |
| A-64 | Hint: set the sampling regions in the topology editor, and which kinds of lights are supported | OfficePanelViews.inc:61 | Help, "Light map: choose lights and LEDs", "Devices and their own effects" and "Settings for the lights" | AMB-29 | same |
| A-65 | Folded "Advanced options" | OfficePanelViews.inc:63 | All rows are open in Settings and are found by its search | AMB-06, AMB-36 | same |
| A-66 | Smoothing: time-based, or EMA independent of the frame rate; default time | OfficePanelViews.inc:65 | Settings, "How changes are smoothed": Over a set time, By a share of each picture | AMB-14, AMB-38 | same |
| A-67 | Adaptation time 0 to 2000 ms, step 20, default 140 | OfficePanelViews.inc:65 | Settings, "Smooth changes", same | AMB-38 | same |
| A-68 | Brightness baseline 0 to 2, step 0.05, default 1 | OfficePanelViews.inc:66 | Settings, "Brightness", 0 to 200 %, step 5 | AMB-38 | same: in percent |
| A-69 | Minimum luminance 0 to 255, step 1, default 0 | OfficePanelViews.inc:66 | Settings, "Never darker than (of 255)", same | AMB-38 | same |
| A-70 | "Follow main display brightness", default on | OfficePanelViews.inc:66 | Settings, "Dim with the display", default on | AMB-16, AMB-29 | same |
| A-71 | Its tooltip: reads the dimming applied to the main display, also by other programs; multiplies the baseline; never changes the display | OfficePanelViews.inc:66 | Not said (searched as above) | AMB-29 | missing |
| A-72 | "Applied display factor: n.n%" | OfficeControl.cpp:593 | State, Display: "Dims the lights to n%", whole percent; Details has the exact number (AmbientPage.State.cs ShowDoing) | AMB-37 | differs: no decimal, and not beside the setting |
| A-73 | Behind it: "off", "following", "waiting for active display", "read unavailable; retaining last factor", "read unavailable; using baseline", tooltip with the error | OfficeControl.cpp:593-594 | "Its brightness cannot be read: ..." with the error; no line while it is off. The engine keeps the last factor, or uses 1 before the first one (levels.rs `Display`), without saying so | AMB-37 | differs: not said which value counts when it cannot be read, nor that it still waits for the display |
| A-74 | Every number has a field with arrows that repeat while held; mouse wheel and Up/Down change it by a step | OfficeInputs.h:10-46; OfficeControl.cpp:507-517 | A field for the typed value (Enter or leaving it). No arrows, and the wheel and Up/Down do nothing in the field (AmbientSettings.Range) | AMB-38 | differs: single steps only with the arrow keys on the slider |
| A-75 | The wheel moves the sliders | OfficeStyle.h:99-115 | On the levels of the Lights tab and in quick controls by 2; not on the sliders in Settings and not on Blur in Light map (AmbientSettings.Range, AmbientMapTab.BuildBlur) | AMB-38 | differs: no wheel in Settings and on Blur |
| A-76 | Sliders jump to the point that is clicked and can be dragged | OfficeStyle.h:99-115 | Same for all sliders (App.xaml, style Slider) | AMB-38 | same |

## 6. Dialog "Fullscreen app profiles"

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-77 | Button "Fullscreen app profiles..." opens a dialog | OfficePanelViews.inc:58; OfficeControl.cpp:474-478 | Settings, "Levels in fullscreen programs", open on the page (AmbientSettings.Lists.cs BuildPrograms) | AMB-29 | same |
| A-78 | Introduction: the usual levels return when the program leaves fullscreen on the main display | OfficeFullscreenProfilesEditor.h:62 | Not said (searched as above) | AMB-29 | missing |
| A-79 | Field for the program's name with "Add app", Enter works too | OfficeFullscreenProfilesEditor.h:63-64, 82 | "Add a program..." asks for the file's name; Enter works | AMB-29 | same |
| A-80 | "Browse..." for *.exe | OfficeFullscreenProfilesEditor.h:83 | "Browse..." | AMB-29 | same |
| A-81 | Message for a name that is none | OfficeFullscreenProfilesEditor.h:43 | "A program is named by its file, like player.exe." | AMB-29 | same |
| A-82 | List of the programs, a program that is there already is selected instead of added twice | OfficeFullscreenProfilesEditor.h:44-46, 67 | List "Program"; adding one that is there selects it (AddProgram) | AMB-29 | same |
| A-83 | "Remove profile" | OfficeFullscreenProfilesEditor.h:84 | "Remove" | AMB-29 | same |
| A-84 | For each light a tick and a level 0 to 100 %, step 1; without a tick the general level is shown | OfficeFullscreenProfilesEditor.h:69-76 | A tick and a slider 0 to 100 %, step 1; the slider is hidden without a tick; a new one begins with the general level (BuildProgramRows) | AMB-16, AMB-29 | differs: the level that counts without a tick is not shown |
| A-85 | A picture of each light in the row | OfficeFullscreenProfilesEditor.h:71 | The name only | AMB-29 | differs: no picture |
| A-86 | Hints: lights without a tick use the general level and its value; the level of all lights and of each light still count; a program is known by its file's name also after an update | OfficeFullscreenProfilesEditor.h:77 | Only "A program is named by its file" after a wrong name; the rest is not said | AMB-29 | missing |
| A-87 | "Use profiles" and "Cancel", then "Apply settings" | OfficeFullscreenProfilesEditor.h:78-80 | Counts at once, each level can be set back and a program removed | AMB-07 | differs: levels tried for a program cannot be cancelled |

## 7. Presets

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-88 | Balanced, Cinema, Gaming, Calm and Reset with their values | OfficePanelViews.inc:62; OfficeControl.cpp:523-532 | Settings, "Ready-made values": Balanced, Cinema, Gaming, Calm, Standard with the same values (AmbientSettings.Lists.cs ReadyMade, Standard) | AMB-38 | same |
| A-89 | "Reset" also puts the fullscreen level back to 50 % | OfficeControl.cpp:529 | "Standard" leaves it as it is (`Standard()` has no such value) | AMB-38 | differs |
| A-90 | A preset fills the fields and counts after "Apply settings" | OfficeControl.cpp:523-532 | It counts at once; no way back, see section 2 | AMB-38 | differs: a ready-made set cannot be looked at and dropped |

## 8. Standby effects

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-91 | Hold last image, Slow fade, Dim glow, Pulse, Rotating colours, Aurora, Ember, Off; default Hold | OfficePanelViews.inc:67 | Settings, "Standby effect": Keep the last colours, Fade out, Dim glow, Pulse, Turning colours, Aurora, Ember, Off | AMB-14, AMB-38 | same |
| A-92 | Standby brightness 0 to 1, step 0.01, default 0.15 | OfficePanelViews.inc:67 | "Its brightness", 0 to 100 %, step 1, default 15 | AMB-38 | same: in percent |
| A-93 | Hint "Lock or display sleep always turns the lights off. Unlock or wake resumes capture." | OfficePanelViews.inc:67 | State says it while it is so ("Dark: the PC is locked"). As a rule it is in neither Settings nor Help | AMB-15 | missing |
| A-94 | "Test standby" for every effect | OfficePanelViews.inc:68 | "Show it on the lights" for six of the eight; hidden for "Keep the last colours" and "Off" (BuildStandby, `Moves`) | AMB-38 | differs: two effects cannot be tried |
| A-95 | "Stop test / return to ambience", only usable in a test | OfficeControl.cpp:617 | "Stop showing it" at the same button; "Stop the test" in State, only there in a test | AMB-29, AMB-37 | same |
| A-96 | "Ambience running", "Temporary test active", "Lights resting · resumes automatically", "Lights resting · waiting for activity" | OfficeControl.cpp:602 | "On", "They show the standby effect" or another test, "Dark: ..." with the reason, "Dark: nobody has touched the PC since it woke up" (AmbientState.Doing) | AMB-37 | same |

## 9. Settings page

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-97 | "Integrated OpenRGB engine" with a sentence on how it runs | OfficePanelViews.inc:112 | Settings, Ambient lights: the switch for Pathweft's engine with its explanation, the change over and back (AmbientSwitch.cs); Help, "Lights that follow the screen" | AMB-10, AMB-32 | same |
| A-98 | "Settings and logs": the folder's path | OfficePanelViews.inc:113 | Pathweft's Settings, Data location, shows the settings folder; the lights' part is the folder `lights` in it. "Open the log" opens the log folder | AMB-34, AMB-37 | differs: not the folder the program that answers really uses |
| A-99 | Connection words and "Check engine" | OfficePanelViews.inc:114 | Asked each second by itself, the answer is in State (AmbientPage poll) | AMB-37 | better, replaces it: always up to date |
| A-100 | "Reduce interface motion", default off; "Could not save panel preferences" when that fails | OfficePanelViews.inc:116; OfficeControl.cpp:481 | Settings, Appearance, "Animations" does it for all of Pathweft (Motion.cs), but the day ring asks only Windows' own setting (AmbientSundial.cs:57) | - | differs: "Preview a day" still moves smoothly with Animations off |
| A-101 | Hint on sign-in and Exit | OfficePanelViews.inc:117 | Help, "Lights that follow the screen" | AMB-10 | same |
| A-102 | "Recover / resume lighting" | OfficePanelViews.inc:117-118; OfficeAmbience.cpp:929-937 | State, "Start again", tooltip "Look for the picture and the lights anew" | AMB-37 | same |
| A-103 | "Pause / resume output" | OfficePanelViews.inc:117; OfficeAmbience.cpp:938 | Lights tab, On and off, Lights, "Change"; also the tile in quick controls | AMB-04 | same |
| A-104 | "Open logs" | OfficePanelViews.inc:117 | State, "Open the log"; "There is no log yet." without one | AMB-37 | same |
| A-105 | About: name, version, one sentence | OfficePanelViews.inc:119 | Settings, About, and Help | - | same |
| A-106 | About: credit for the interface and the animations, by EDAmbilight | OfficePanelViews.inc:119 | In docs/THIRD-PARTY-NOTICES.md and as a licence beside the page's files; nothing in the program's pages (searched *.xaml, *.cs) | AMB-41 | differs: not shown in the program |

## 10. Preview page

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-107 | "Live capture": the picture the lights follow, 640 px wide | OfficePanelViews.inc:123; OfficeAmbience.cpp:456 | Light map, the picture behind the areas, 640 px wide (sample.rs `PREVIEW`) | AMB-26, AMB-40 | same: one picture for map and preview |
| A-108 | Switch "Show actual LED output", default on: colours of all lights over the picture, or the bare picture | OfficePanelViews.inc:123; OfficeControl.cpp:386-401 | Light map, "Colours", kept for the next time; "All" shows every light. With Colours off the outlines of what is selected stay, and something is always selected (AmbientMap.Pick) | AMB-40 | differs: the picture is never without outlines |
| A-109 | Spatial blur 0 to 10 %, step 0.1, shown in the picture before it is applied | OfficePanelViews.inc:123 | Light map, "Blur", same range and step, seen while it is moved, typed value; also in Settings | AMB-38, AMB-40 | differs: it is seen while it moves, but it counts without Save |
| A-110 | The picture is new five times a second | OfficePanelViews.inc:129 | Four times a second (AmbientMapTab.cs poll, 250 ms) | AMB-40 | differs: 250 ms instead of 200 ms |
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
| A-119 | Also: input desktop, captured display and its bounds, name of the display whose brightness is read and whether it was read yet, source window, skipped frames, LED writes, age of the picture, delay from picture to lights, time to send, first picture after a change of source, load time and error of the wallpaper picture, state of the wait for input, thread, time of the report | OfficeAmbience.cpp:1498-1521 | Not in the report (engine.rs `report`, control.rs `status`); the load time, the wallpaper error and the display's bounds are in the log only | AMB-37 | missing |
| A-120 | Status file `office-ambience-status.json`, written when the state changes | OfficeAmbience.cpp:1533-1545; OFFICE.md:98-104 | None (searched native/pathweft-lights/src). The state is read through the pipe, the log has the changes | AMB-34 | missing |
| A-121 | Log of 8 files of 4 MiB each | OFFICE.md:112-114 | 8 files of 4 MiB each (log.rs) | AMB-34 | same |
| A-122 | A line on its health every 10 seconds | OfficeAmbience.cpp:1494 | Every 60 seconds, none at rest (engine.rs `HEALTH`) | AMB-34 | differs: six times fewer, and none while the lights rest |
| A-123 | Events with old and new source, its program, process and window class, thread; capture steps from create to release; the value of a changed level; awake starting and ending; the first wallpaper picture sent | OfficeAmbience.cpp:896-974, 1308, 1340, 1482; OFFICE.md:106-111 | Source changes with number and kind, fullscreen programs by name, first picture, release steps, errors, rests, displays, lights, commands by name (engine.rs, capture.rs, control.rs, events.rs). Not: the program of a maximised window, the value set, awake changes, thread, steps of creating a capture | AMB-34 | differs |
| A-124 | No window titles and no pictures in the log | OFFICE.md:109-112 | Same, and no addresses or keys (log.rs) | AMB-34 | same |
| A-125 | An error of the log itself is shown | OFFICE.md:116 | State, row Log | AMB-37 | same |

## 12. Help page

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-126 | What the lights follow: always Windows' main display; the wallpaper behind floating windows; a maximised or fullscreen program there comes first; other displays never take over; a change of the main display or undocking is followed by itself; the map stays | OfficePanelViews.inc:125 | Help says that State names the program or wallpaper they follow (HelpRowsLights.cs), but not this rule (searched "main display" and "wallpaper" in Help and Settings) | AMB-12, AMB-29 | missing |
| A-127 | How to select, move, resize, turn, zoom and undo in the map | OfficePanelViews.inc:125 | Help, two rows "Light map: ..."; details in list B | AMB-29 | same |
| A-128 | Saving, devices and what to do when something fails | OfficePanelViews.inc:125 | Help, "Lights: levels and state", "Devices and their own effects" | AMB-29 | same |
| A-129 | Button "Open topology editor" | OfficePanelViews.inc:125 | Help rows have no links (HelpWindow.xaml.cs has only its list of topics) | AMB-29 | missing |

## 13. Tray icon and its menu

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-130 | Its own icon beside the clock | OfficePanelViews.inc:144-146 | Pathweft's icon, that of its window or of the helper; or the readout in the taskbar (Chrome.cs ApplyTray; Thermals/ThermalsHost.cs ShowTray) | AMB-30 | better, replaces it: one icon for everything |
| A-131 | A click opens the sliders | OfficePanelViews.inc:145 | A click opens quick controls; the sliders are behind the arrow of the tile "Ambient lights" (QuickControlsModel.Ambient.cs) | AMB-30 | differs: one click more |
| A-132 | The same click that closes the panel does not open it again (300 ms) | OfficeLightController.h:179 | Same (Thermals/QuickControlsWindow.cs) | AMB-30 | same |
| A-133 | A double click opens the light panel | OfficePanelViews.inc:145 | It opens Pathweft with its files (Chrome.cs); the Lights page is one step further | AMB-30 | differs |
| A-134 | Tooltip: "Lighting: enabled / disabled", "Screen: n K · n% · enabled / disabled / paused" | OfficeScreenPanel.inc:105 | "Pathweft" (Chrome.cs) or "Pathweft thermals" (Thermals/ThermalsHost.cs). The bulb in the toolbar tells the lights' state, inside the window only | AMB-30 | missing |
| A-135 | "Open" shows the light panel | OfficeScreenPanel.inc:164 | "Open Pathweft" and "Quick controls"; the Lights page is reached by the button in quick controls or the shortcut | AMB-30, AMB-48 | differs: no entry that leads to the page |
| A-136 | "Enable lighting", only while they are off | OfficeScreenPanel.inc:76, 166 | Quick controls, tile "Ambient lights": click, or "On" under the arrow | AMB-30 | better, replaces it: a tile that shows the state |
| A-137 | "Disable lighting": until enabled again, until sunrise, 1, 5, 15, 30 minutes, 1, 3, 6, 12 hours, 1 day | OfficeScreenPanel.inc:167-171 | Same choices under the arrow, and in "Change" on the Lights tab (AmbientPage.PauseMinutes) | AMB-30, AMB-48 | better, replaces it: also changed into another time while off |
| A-138 | "Enable screen adjustments" and "Disable screen adjustments" with the same times | OfficeScreenPanel.inc:166-172 | Tile "Warm screen" with the same choices, and Warmer, Cooler, Brighter, Dimmer besides | AMB-30 | better, replaces it: more in the same place |
| A-139 | Awake: Automatic for maximised and fullscreen programs | OfficeAwakePanel.inc:37 | Tile "Keep awake", "Automatic, by maximised programs"; Lights tab and Settings too | AMB-18, AMB-30 | same |
| A-140 | Awake: on interval, with the times from the settings | OfficeAwakePanel.inc:16-21, 38 | "For ..." with the same times; the list can be changed in Settings | AMB-18, AMB-29 | same |
| A-141 | Awake: until a date and time | OfficeAwakePanel.inc:39 | "Until" with a field in quick controls; "Until a time or a date..." on the Lights tab and in Settings | AMB-43 | same |
| A-142 | Its dialog: field with a calendar, "ddd dd MMM yyyy HH:mm", not before now, begins with the present end or in an hour, stays open when refused | OfficeAwakePanel.inc:25-33 | A text field, begins with the full hour one to two hours ahead even when an end is set, a wrong text is refused with an example (AmbientTime.cs) | AMB-43 | differs: no calendar, the present end is not filled in, and on the Lights tab and in Settings the question closes on a wrong text |
| A-143 | Awake: indefinitely; Off, using the power plan | OfficeAwakePanel.inc:40-41 | "Always" and "Off" | AMB-30 | same |
| A-144 | Awake: "Keep screen on", fixed on in Automatic, not there for Off | OfficeAwakePanel.inc:15, 43 | "Keep the screen on too", hidden in Automatic and Off | AMB-30 | differs: hidden in Automatic, where the old menu shows it ticked and fixed, and in Off, where it is shown and cannot be used |
| A-145 | Line with what is kept on: until when, automatic, power plan, PC only, PC and screen | OfficeAwakePanel.inc:23 | The state above the choices and on the Lights tab (AmbientState.AwakeSay) | AMB-43 | same |
| A-146 | The same line shows an error of Awake | OfficeAwakePanel.inc:22-23 | On the Lights tab and in Settings; quick controls do not show it (QuickControlsModel.Ambient.cs) | AMB-30, AMB-43 | differs: not in quick controls |
| A-147 | A refused change opens a message box | OfficeAwakePanel.inc:7 | The sentence stays in quick controls or under the page (QuickControlsWindow.Levels.cs Say) | AMB-07 | better, replaces it: nothing to click away |
| A-148 | Exit | OfficeScreenPanel.inc:172 | See section 4 | AMB-10 | differs: as A-32 |
| A-149 | Icons at the entries, themed menu | OfficeScreenPanel.inc:173-178 | Tiles with a sign each; the menu has Pathweft's look | AMB-30 | same |

## 14. Lighting mixer

| # | In the old program | Old source | In Pathweft | Requirement | Verdict |
|---|---|---|---|---|---|
| A-150 | "All lights" and one row for each connected light, 0 to 100, step 1, page 10 | OfficeLightController.h:86-97, 202, 213-223 | Quick controls, tile "Ambient lights", and the Brightness card on the Lights tab; same steps (QuickControlsWindow.Levels.cs LevelRow; AmbientPage.NewRow) | AMB-03, AMB-30 | same |
| A-151 | Click to a point, drag, wheel by 2 | OfficeLightController.h:40-62 | Same in both places | AMB-48 | same |
| A-152 | The number beside the slider | OfficeLightController.h:92 | Percent; can also be typed on the Lights tab | AMB-03, AMB-48 | same |
| A-153 | Click on the picture: to 0 and back to the level before, 100 when there was none | OfficeLightController.h:94-95 | Click on the sign: same, the tooltip says where it goes back to | AMB-03, AMB-48 | same |
| A-154 | A picture of its own for each light | OfficeLightController.h:90; OfficeDeviceIcons.h | The same bulb, or a cross at 0, for every light (LevelRow, NewRow); different signs are on the Devices tab only | AMB-48 | differs |
| A-155 | Long names are cut, the tooltip has all | OfficeLightController.h:89 | Same | AMB-48 | same |
| A-156 | One change at a time, only the newest value is sent | OfficeLightController.h:98-109 | Same (SendLevelsAsync in both) | AMB-07 | same |
| A-157 | After a refusal the slider goes back and the reason is shown | OfficeLightController.h:106 | Same | AMB-07 | same |
| A-158 | Lights that are not connected are hidden and keep their level | OfficeLightController.h:219-222 | Same (AmbientPage.ShowState; QuickControlsModel.Ambient.cs) | AMB-03 | same |
| A-159 | Unusable until the first state has come | OfficeLightController.h:181 | The tile is there only once the light program has answered, and marked when it stops answering | AMB-30 | same |
| A-160 | Pin "Keep open", then also above other windows | OfficeLightController.h:200, 208 | Pin "Keep open"; the panel is always above others (QuickControlsWindow.Levels.cs Pin) | AMB-48 | same |
| A-161 | "Collapse / expand devices" leaves only All lights | OfficeLightController.h:201, 209 | None: the rows of all lights are always there and scroll (searched QuickControlsWindow*.cs) | AMB-48 | missing |
| A-162 | "Open Office Ambilight" at the foot | OfficeLightController.h:206-207 | "Open the page in Pathweft" in the heading of the tile's choices | AMB-48 | same |
| A-163 | Esc or a click elsewhere closes it | OfficeLightController.h:174-175 | Same; Esc first goes back to the tiles | AMB-30 | differs: Esc goes back a step instead of closing |
| A-164 | Opens above the icon, grows upwards, scrolls when there are more lights than fit | OfficeLightController.h:120-136 | Same place; the choices scroll above 300 px (QuickControlsWindow.cs) | AMB-30 | same: scrolls sooner |
| A-165 | See-through background; plain when Windows' transparency is off or high contrast is on | OfficeLightController.h:142-156; OfficeFlyoutMaterial.h:24-33 | The Start menu's glass, as set in Settings for the Start menu (StartMenuSkin.ApplyGlass). It asks neither for Windows' transparency switch nor for high contrast | AMB-30 | differs: no plain background in those two cases |
