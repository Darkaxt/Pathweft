# Implementation plan

Authority: [SPECIFICATION.md](SPECIFICATION.md). This file says how the open work is divided. The state of each stage is
only in its issue (label `stage`, milestone "Implementation plan"): `stage:active` is the one being worked on, closed is
verified complete. Completed stages are in
[plan-archive/IMPLEMENTATION-PLAN-ARCHIVE.md](plan-archive/IMPLEMENTATION-PLAN-ARCHIVE.md) with their verification records
in [verification](verification).

## Stage map in execution order

| Stage | Issue | Requirements / complete outcome | Prerequisites | Acceptance evidence |
| --- | --- | --- | --- | --- |
| S249 - Downloads: many more sites of JDownloader, and names that Control D blocks | #441 | HOST-01 to HOST-11 for the remaining file hosts, then the shared video-sharing script and media sites; DL-32 (with S248) | S246 | Host tests with invented answers for each site, each script compared with its Java source; downloads scenario for DL-32; audit before every push of host files. |
| S285 - Downloads: videos that a site streams in pieces | #727 | STREAM-01 to STREAM-16 ([DOWNLOADS-STREAMS.md](DOWNLOADS-STREAMS.md)): the engine fetches the pieces, then choices, names, Settings, programs and agents, FFmpeg in the package, the shared site scripts | approach audit of the list | Service tests with a made-up site for each kind of playlist, pause, restart, a missing piece and live; downloads scenario for the choices; a real public test stream played to the end |
| S287 - Video converter | #730 | CONV-01 to CONV-16 ([VIDEO-CONVERTER.md](VIDEO-CONVERTER.md)): the converter program with its queue, the page and other ways in, the take-over | approach audit of the list; FFmpeg in the package (S285) | Service tests with made-up lock events and small made-up videos of each container; page and settings scenarios; the browser messages replayed against both programs; a side by side comparison with the original |
| S284 - Network: Tailscale activity and Taildrop history | #728 | TAIL-01 to TAIL-17 ([NETWORK-TAILSCALE.md](NETWORK-TAILSCALE.md)): the recorder, the page, alerts, automations, agents | approach audit of the list | Checks with a made-up Tailscale pipe; network and automations scenarios |
| S282 - VaultDrive vaults | #506 | VAULT-01 to VAULT-12 ([VAULTDRIVE.md](VAULTDRIVE.md)): sizes of a vault, the mounted drive in the sidebar, nothing kept, lock and unlock, agents | a VaultDrive build with the host protocol for the last test only | Checks with a made-up host pipe and a made-up vault folder; sizes, browse-120, transfers, full scenarios; one run with the real program |
| S286 - Speed and polish of the older lists | #729 | The points still true of these issues, in four parts with files of their own | - | Debug build; browse-120, full, existing, sizes, modes, settings, network scenarios; pictures |
| S245 - Performance: AMD processor tuning | #442 | Curve offset per core and boost offset, as in the toolkit; needs PawnIO inside the hardware service. The rest of audit issue 264's row P19 | S240 | Audit, scenarios with fakes, release |
| S6e - Owner trial and final release | #443 | SAB-05 (live trial and delivery) | S6f | Coordinated trial on the owner's machine with physical input, his monitors and DPI, Explorer restart, Pathweft exit, setting off, Pin/Unpin through Windows' Start Menu Pin handler (carried from S6c); final S6 release and verification record |
| S7 - Everything filesystem search and Outlook indexing scope | #444 | EVERYWHERE-01..05; affected SEARCH/CORE/LIFE/SHELL criteria | S6 COMPLETE; consumer/semantics/scope inventory before migration | Final dependent Windows-search work: real Everything file results with selected roots excluded from indexing, WSearch/Outlook retained, explicit exceptions, mail/reboot/recovery and verified migration/package delivery in S7. |
