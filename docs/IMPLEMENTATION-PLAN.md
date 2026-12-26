# Implementation plan

Authority: [SPECIFICATION.md](SPECIFICATION.md). This file says how the open work is divided. The state of each stage is
only in its issue (label `stage`, milestone "Implementation plan"): `stage:active` is the one being worked on, closed is
verified complete. Completed stages are in
[plan-archive/IMPLEMENTATION-PLAN-ARCHIVE.md](plan-archive/IMPLEMENTATION-PLAN-ARCHIVE.md) with their verification records
in [verification](verification).

## Stage map in execution order

| Stage | Issue | Requirements / complete outcome | Prerequisites | Acceptance evidence |
| --- | --- | --- | --- | --- |
| S276 - Ambient lights by Pathweft itself (S270 to S276) | #344 | Owner 2026-12-25: "do you think you could create a branch in that project and work on fully migrating Ambilight as it is now but matching the design/layout logic of Pathweft?" AMB-10 to AMB-35, rulings, review focus and ledger in [AMBILIGHT.md](AMBILIGHT.md); replaces S254 and S255; issue 344 | S263 | Engine checks, lights, thermals, settings, full and other-pcs scenarios, audit, release; the change-over on the owner's PC afterwards |
| S278 - Public links of mega.nz | #439 | Owner 2026-12-26 on leaving Mega out: "this is not an excuse not to fix it". Requirements, the choice (the service speaks the public link protocol itself) and what was not chosen (MEGAcmd, the SDK) in issue 439; they become HOST-17 | S276 | Service tests with made-up files against a local server, downloads scenario, audit, release |
| S279 - The pictures game files hold | #440 | Owner 2026-12-26: "review that most ROMs that support it gets their banner extracted?" GAME-09 to GAME-13 in [GAMES.md](GAMES.md) | S278 | Games scenario with made-up files and keys, settings scenario, audit, release |
| S280 - Full parity with Office Ambilight | #505 | Owner 2026-12-26: "I want full feature parity before moving". AMB-36 to AMB-48 in [AMBILIGHT-PARITY.md](AMBILIGHT-PARITY.md), Help (AMB-29) | S276 as released | Engine tests with fakes; lights, thermals and settings scenarios with both fake programs; rendered pictures; comparison with the old sources; audit; release |
| S249 - Downloads: many more sites of JDownloader, and names that Control D blocks | #441 | HOST-01 to HOST-11 for the remaining file hosts, then the shared video-sharing script and media sites; DL-32 (with S248) | S246 | Host tests with invented answers for each site, each script compared with its Java source; downloads scenario for DL-32; audit before every push of host files. |
| S245 - Performance: AMD processor tuning | #442 | Curve offset per core and boost offset, as in the toolkit; needs PawnIO inside the hardware service. The rest of audit issue 264's row P19 | S240 | Audit, scenarios with fakes, release |
| S6e - Owner trial and final release | #443 | SAB-05 (live trial and delivery) | S6f | Coordinated trial on the owner's machine with physical input, his monitors and DPI, Explorer restart, Pathweft exit, setting off, Pin/Unpin through Windows' Start Menu Pin handler (carried from S6c); final S6 release and verification record |
| S7 - Everything filesystem search and Outlook indexing scope | #444 | EVERYWHERE-01..05; affected SEARCH/CORE/LIFE/SHELL criteria | S6 COMPLETE; consumer/semantics/scope inventory before migration | Final dependent Windows-search work: real Everything file results with selected roots excluded from indexing, WSearch/Outlook retained, explicit exceptions, mail/reboot/recovery and verified migration/package delivery in S7. |
