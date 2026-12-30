### Windows apps fixes and automatic fork detection (S139)

Owner on 1.1.168 (2026-12-07, verbatim; private names redacted), with two screenshots of Windows apps:
1. "Windows App took a while to load, and this time as well the Filters panel was enabled from the start."
2. "The top left toggle is rendering cut off. Also [a VPN client] appears as an available update which likely will conflict with [the owner's fork of it], can you verify that and think of a way to autodetect this type of situation?"

Product thread findings on the owner's PC (read-only; names kept private): the fork installs inside the VPN client's folder under another publisher, and it has replaced the client's own service and command-line programs with builds that carry no version stamp, while the client's Windows Installer registration still records its own version. A package-manager update would reinstall the client's files over the fork. The filter pane opened because its default was open; the owner's "closed" choice was saved 27 seconds after the screenshot. The header toggle is 40 px wide in a 52 px column whose header padding left 30 px. The load runs the Windows apps scan, then manager detection and installed lists, then the update lists, one after another.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

### Windows apps package manager (S138)

Owner direction (2026-12-07, verbatim; private names redacted):
1. "Consider if UnigetUI could fit inside our product and which features would be relevant. The main issue I have with UnigetUI is its tendency to override our custom forks if we don't create exceptions/disable the update pipeline in the tool. And the requirement to leverage UAC permissions which we already have granted in Pathweft."
2. "do you realize that UniGet UI is a package manager that supports around 8 different sournces? How are you suggesting only to uspport WinGet?"
3. "I agree on the Pathweft own page, but I think the UniGetUI layout search/updates/isntalled/bundles (I don't need bundles) and settings structure make it a good candidate not just an inpiration source. I would like you to test the craft anything skill to integrate it following our standard procedure to overhaul `Maintenance - Windows apps` and the settings page."

Owner decisions (2026-12-07): legal "Clear; reuse adapters" (UniGetUI MIT adapters only; UI and settings are Pathweft's own WPF); scope "Accept as proposed"; two releases: **P1a (S138)** covers the Discover / Updates / Installed views, nine package managers, operations queue, typed administrator-session elevation, and a minimal editable fork list with hard gate; **P1b (a later stage; S139 became the 1.1.169 fixes)** covers full fork recognition, native pins, fork release notifications, Settings "Packages" group, and scheduled checks.

Requirement rows moved to [`SPEC-MAINTENANCE.md`](../SPEC-MAINTENANCE.md).

