# Pathweft on other PCs (S241)

Owner (2026-12-23): "could you use the Astra auditor to check that all the modules in the app adapt to their detection, or not, in other potential PCs". The audit answered no and filed the issues named below. This stage closes them.

Three rules decide every case here:

1. **Unknown is a value.** A failed or missing reading is shown and handled as unknown. It is never a zero, an "off", a "not there", a default, or a change.
2. **The one the user chose, or none.** A setting, a firmware image or a saved effect belongs to one device. When that device cannot be told apart from another, nothing is sent and the user is asked to choose.
3. **Nothing is removed or replaced before its copy or its previous content is certain.**

## Files, notes and storage

| ID | Requirement | Issue |
| --- | --- | --- |
| PC-01 | Moving to or from a server removes a source file only after that file itself arrived whole. A folder is removed only when every member of it, listed again just before, was moved; files that were skipped, not listed, refused or have arrived since stay, and the transfer says how many and why. Two names that differ only in case and would land on one file count as a clash, also inside a folder. Acceptance (scenario, a scratch folder and the loopback server): a skipped member, two case siblings, a member that cannot be read, a folder that cannot be listed and a member added during the transfer all stay; nothing else does. | 287 |
| PC-02 | Compare and folder sync keep names that differ only in case apart in case-sensitive folders, and say "Not compared" for a folder or file that could not be read. Such rows, and everything under them, offer no action, and "Sync all" leaves them out and says so. Acceptance (scenario with a case-sensitive scratch folder and one denied by its permissions). | 292 |
| PC-03 | "Remove leftovers" promises the Recycle Bin only where it applies. A target whose volume has none, whose bin is off or that is too large for it is not removed by the normal button; it is listed as "Would be deleted for good" and needs its own confirmation. The same holds for the elevated path. Afterwards the result counts what is in the bin, not what has gone. Acceptance (scenario with a fake shell). | 302 |
| PC-04 | Lists that Pathweft keeps in files (workspaces, aliases, collections, history, saved searches, custom actions, folder profiles) tell a missing file from one that cannot be read. While a file cannot be read, nothing is written over it: a change is held, the user is told that the list is not saved yet, and it is merged into what the file holds once it can be read. A damaged file is kept aside under another name before a new one is written. Acceptance (scenario): a list locked at the first look and changed meanwhile keeps every earlier entry. | 305 |
| PC-05 | Tags, ratings and comments of two files whose names differ only in case stay apart where the folder is case-sensitive; elsewhere the lookup ignores case as before. Existing notes keep working. Acceptance (scenario): reading, changing and clearing one leaves the other as it was. | 323 |
| PC-06 | The first start tries a data drive before it remembers it: a drive on which the folders cannot be made is passed over, the next suitable one is taken, and with none left the user chooses. An existing choice is never changed silently. Acceptance (service-free test with a fake drive list). | 301 |
| PC-07 | Everything the start reads of the profile and settings is inside its error handling: a locked, denied or damaged file, or an empty pointer to the storage, leads to the existing storage message with Retry, never to a crash, a silent end or defaults written over the settings. Acceptance (scenario). | 303 |
| PC-08 | A portable copy in the root of a drive uses that drive's own Data folder, whatever folder it is started from. Acceptance (unit check over path forms). | 304 |
| PC-09 | "Copy from StartAllBack" is offered and does something only when StartAllBack's settings are there at that moment; otherwise it says so and the Pathweft settings stay byte for byte. The initial take-over at the first start is unchanged. Where no other start menu is known, texts say "the usual Start menu". Acceptance (scenario with a test key). | 293 |

## Devices, laptop and automations

| ID | Requirement | Issue |
| --- | --- | --- |
| PC-10 | A cooler firmware update belongs to the unit that was confirmed: after the change to the update mode and after every wait, the opened interface must have the same owner as the confirmed unit, or the update stops before anything is written. Two matching interfaces stop it. Acceptance (scenario, fake devices): a swap during the download, a second unit. | 288 |
| PC-11 | Saved cooler control belongs to one unit, named by the most stable identity the device offers. Another unit, or a second one, is shown and left alone, also over Bluetooth, until the user chooses it ("Use this cooler"). A cooler reached by cable and by Bluetooth has an identity for each; every one the user confirmed is kept, so it asks once, not at every change. Settings saved before this stage are given to the only unit present at the first start; with two present the user chooses. Acceptance (fakes): A out and B in sends nothing to B. | 290 |
| PC-12 | The same for lighting devices: the switch that lets Pathweft control one belongs to that unit. Two of the same model that cannot be told apart need the switch again after they were plugged in differently. Acceptance (fakes). | 289 |
| PC-13 | The four-zone keyboard is controlled only when exactly one interface of the laptop's own keyboard matches; with none or several nothing is sent, and the Laptop page says why. A saved preset is replayed only to it. Acceptance (fakes). | 299 |
| PC-14 | Power has three states: mains, battery, unknown. Unknown allows no mode that needs mains, fires no event and changes no remembered state. Charging is shown only when the battery says it charges. Acceptance (fakes): mains, unknown, mains fires nothing. | 291 |
| PC-15 | An event of the laptop fires only between two known states: a missing graphics reading keeps the last known one. A detection that failed (not one that found nothing) is tried again with growing waits. Acceptance (fakes). | 311, 312 |
| PC-16 | The event editor offers only events and values this PC can have; a saved rule with another one stays, marked "Not on this PC". Acceptance (scenario). | 313 |
| PC-17 | The temperature, the readiness of the sensor service and the state of the PawnIO driver are three facts. A missing temperature names the driver only when the service says the driver is the reason; a temperature that is there is never denied. Acceptance (scenario): all combinations. | 314 |
| PC-18 | A spike whose stored temperature is missing or damaged is left out of lists, jumps and charts. Acceptance (test). | 307 |
| PC-19 | "On-screen display through RTSS" says "RTSS is not running" when nothing takes the values, and looks again at most every 30 seconds, or at once on Refresh. Acceptance (scenario). | 300 |
| PC-20 | Stability events tell "none", "not readable" and "only a part" apart, on the Performance card too. Acceptance (scenario). | 324 |
| PC-21 | A cooler request that an older hardware service refuses is not repeated until that service was replaced or restarted, or Refresh is pressed. Acceptance (fake pipe): one request, not one per sample. | 325 |
| PC-22 | The taskbar readout shows only where it fits: on a bar at the side, or one that is hidden, it stays away. Acceptance (scenario with fake rectangles). | 294 |

## Performance, network and packages

| ID | Requirement | Issue |
| --- | --- | --- |
| PC-23 | CPU figures cover all processor groups. Where one group's reading would be all there is, the total says so instead of standing for the PC. Acceptance (test with two made-up groups, one busy, one idle: 50 %). | 295 |
| PC-24 | A graphics card that arrives or leaves while Pathweft runs appears and goes in Performance and Thermals without a restart. Acceptance (scenario with fake adapters). | 297 |
| PC-25 | Protect shows Windows Firewall's own state: with the firewall off for the profile in use, or run by another program or a policy, the pills keep showing the rules but the view says "Windows Firewall is off" or "managed by …", and no program is called blocked. A policy that ignores this PC's rules still enforces its own: those read "Blocked", rules of this PC "Block rule". Acceptance (scenario with fake profiles). | 296 |
| PC-26 | Control D joins this PC's programs only with the endpoint confirmed to be this PC. Without one the other devices can still be looked at, and the page asks which one this PC is. Acceptance (scenario with the fake server). | 309 |
| PC-27 | Addresses from 100.64.0.0/10 are called Tailscale only when the adapter is Tailscale's; otherwise "Shared or VPN address". Acceptance (service test). | 310 |
| PC-28 | A row of Chocolatey is "installed" only when the package is on this PC, with every version of the tool. Acceptance (recorded output of versions 1 and 2). | 306 |
| PC-29 | Updating without asking needs proof, independent of the language, that WinGet offers the package normally. Rows from a section that needs explicit choice, or whose section cannot be told, are held and say why. Acceptance (recorded English and French output). | 308 |

## Review Focus

- A PC like the first one: nothing of this may ask for a choice, lose a saved setting or hide a page there. One cooler, one keyboard, one PC endpoint: all keep working without a click.
- An update from 1.1.265 with saved cooler, light and keyboard settings that carry no identity yet.
- A server that answers a listing twice differently, or that drops the connection between the copy and the check.
- A notes database from before PC-05, opened again by 1.1.265 after going back.
- A profile on a drive that wakes slowly at sign-in.
