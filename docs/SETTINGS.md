# Settings window (S239)

Authority for the SETTINGS requirements. Owner (2026-12-23): "Reorganize the Settings page since it has just been growing with each new feature but I see no logic in the order of the different modules."

Until 1.1.264 the window was one flat list of 15 pages in the order they were built: feature settings sat under "Services", the Start menu switch and the sign-in options under "Windows integration", templates, previews, hash columns and the right-click menu under "Files", panes and scrolling under "Appearance", and three pages held one or two buttons each.

## Requirements

| ID | Requirement |
| --- | --- |
| SETTINGS-01 | Groups. The list on the left shows the pages under headings, in the order and with the content of the table below. Headings cannot be selected and are read by screen readers as group names; the arrow keys go from page to page across them. A page that does not apply (Laptop, Lights) is not listed, and a group without listed pages shows no heading. There is no Services page any more. Acceptance (settings scenario): the pages and headings in order; every named control of 1.1.264's window still exists once, on the page the table gives it; every existing way into a page (Quick controls, the tray, the Network view, the Start menu's menu, Win+E route, storage message, Help) opens the right one. |
| SETTINGS-02 | Search. A search field above the list finds settings by the words of their label, heading, page or tooltip, all words in any order, without case or accents. While it holds text the list shows the matching settings with their page; choosing one opens its page, scrolls to the setting and marks it for a moment. Escape or an empty field brings the pages back. Pages that build themselves when opened are searchable before they were opened. A setting that is hidden because its feature is off is found and leads to the switch that shows it. Ctrl+F puts the keyboard in the field. Acceptance (scenario): a word of a label, of a tooltip and of a late-built page each find their setting; choosing it shows and marks it; nothing found says so. |
| SETTINGS-03 | One place per setting. The state and controls of each background service are on the page of what it does: the index on File index, the network monitor on Network monitor, the hardware service at the end of Thermals, downloads on Downloads, Control D on Control D. The switch that makes Pathweft's Start menu open is at the top of the Start menu page. Refresh is on each page that shows a service's state, and opening the page reads it. |
| SETTINGS-04 | Reset. Appearance, Layout, Browsing, Previews and Transfers each have their own Reset for exactly the settings on that page; Data and reset puts all of them back. What "Reset to defaults" leaves alone stays as before (Windows, services, automations, remembered state). Acceptance (scenario): the keys of the five pages together are the keys 1.1.264 reset, none twice, except the five packages.* keys: Maintenance has no page here, so only "Reset to defaults" resets them. |

## Pages

| Group | Page | Holds (heading: content) |
| --- | --- | --- |
| General | Appearance | Theme, backdrop, opacity, background image, accent colour and strength, animations |
| | Layout | Sizes: text size, row height, sidebar, tabs, path bar, file list. Panes: one pane, close the second pane with its last tab. Summary cards. |
| | Windows | Folders (open folders in Pathweft, folder routes), Keyboard (Win+E), Startup and window (notification area, start with Windows, administrator access), Activity (record app activity) |
| | Start menu | The switch, its state, and the Start menu's settings |
| | Notices | Which notices Pathweft shows, where and for how long (TOOLKIT.md) |
| Files | Browsing | Lists (hidden files, shortcuts to folders, smooth scrolling, autoscroll), Tooltips, New files (templates), Hash columns, Right-click menu |
| | Previews | Built-in editor, preview modules, archive working copies |
| | Transfers | Verify, keep the old file until the new one is complete (TRANSFER-20), several at once, sound on permanent delete |
| | File index | The index service, indexed drives and folders, indexed contents |
| | Tags and history | Recent folders, operation history, tags, ratings and comments |
| Internet | Downloads | DOWNLOADS.md, DL-18 |
| | Network monitor | The network service's state and figures, Protect |
| | Network alerts, Network recording, Network protect | NETWORK-PARITY.md, NET-81 to NET-99 |
| | Control D | As before |
| Hardware | Thermals | As before, and the hardware service at the end |
| | Laptop, Lights | As before |
| Automation | Actions | As before |
| | Automation | As before |
| Pathweft | Data and reset | Data location, reset to defaults |
| | About | As before |

## Rulings

- Ruling: the groups use the list's own grouping, not heading entries among the pages - keyboard, screen readers and code see only pages - costs a group style.
- Ruling: search shows single settings, not only pages - with 19 pages a page name is not what one looks for - costs building the late pages when the first letter is typed.

## Review Focus

- Settings opened by a link to Laptop on a PC whose service is still starting: the page opens and stays.
- A long page name or 150% text size in the narrow window: nothing is cut off and the list scrolls.
- Typing in search while the Laptop, Thermals or Automation page is slow or its service is stopped: the search works for the rest.
- Reset on one page changes nothing on another.
