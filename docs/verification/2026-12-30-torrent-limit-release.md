# Release verification: torrents without data keep waiting (issue 816), 2026-12-30

Release 1.1.298 (v1.1.298 = 20c5b1b).

## Audit

Audited by gpt-6.3-astra at 7338347c: AUTHORIZE (over four rounds; 8 findings of this release fixed, 0 declined). Deferred: #854 and #856 to the next repair, 1.1.299; #821 to #832, #843 to #846, #855, #857 and #858 to #729.

## Tested

- Service and engine, all tests with the release settings on the released native source: service 403, aria2 194 (1 ignored), aria2-core 3773 (1 ignored), aria2-rpc 165, whole-engine tests 21 for torrents without data and 5 for short last pieces, doc tests; no failure.
- Release build of the service: pathweft-downloadd.exe, SHA-256 1AB978D2C4818BC2F49C9893CE0D733723C10609AC72505D83E20A3D33F2BF1F.
- App, debug build of the same source: settings 106, no failure.
- Downloads scenarios with the released service, on this PC with local servers and made-up torrents: all twelve parts. Five of them (hosts, mirrors, blocked, at once, mega) stopped in the first run because the folder for their pictures did not exist; repeated with the folder: 81 passed, no failure.
- Package: the finished package's own checks, 2492 passed, none failed; GitHub reports for every file the hash of the built one.

## Delivery

GitHub release v1.1.298 (Latest); GitHub's own SHA-256 of every uploaded file equals the built one. Installing is the owner's step.

## Not verified

- Real torrents and trackers: the tests use peers and trackers of their own on this PC.

## Stage-closure assessment

No consolidation stage is needed; the audit's maintenance issues stay open in the tracker.
