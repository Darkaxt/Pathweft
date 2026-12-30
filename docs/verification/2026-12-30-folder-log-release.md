# Release verification: a followed torrent keeps its folder over a restart, no whole address in the log (issues 868 and 871), 2026-12-30

Release 1.1.300 (v1.1.300 = bee9cfb).

## Audit

Audited by gpt-6.3-astra at bee9cfb2: AUTHORIZE (over three rounds; 3 findings of this release and 2 unsteady tests fixed, 0 declined). Deferred to #729: #823, #879 to #883, #885 to #888, and further cases of #827, #858, #864, #865 and #869.

## Tested

- Service and engine, all tests with the release settings on the released native source: service 426, aria2 196 (1 ignored), aria2-core 3779 (1 ignored), aria2-rpc 165, whole-engine tests 21 for torrents without data and 5 for short last pieces; no failure. aria2-protocol 1381 (2 ignored), with the light test settings on a7181bd9; only tests and texts changed after it.
- The two checks that were not steady (#884, #846): 0 failures in 24 full runs of the test program; before, 18 of 64 and 21 of 66.
- The new checks fail on the code before the repair, each for the described reason.
- Release build of the service: pathweft-downloadd.exe, SHA-256 D5B2C07CF7A234842BA74628C82BAFC40E32B64710E8F201B7CBF9F0FA63D7C0.
- App, debug build of the same source: settings 106, no failure.
- Downloads scenarios with the released service, on this PC with local servers, a made-up TorBox and made-up torrents: all twelve parts, 115, 66 and 139 passed, no failure.
- Package: the finished package's own checks, 2492 passed, none failed; GitHub reports for every file the hash of the built one.

## Delivery

GitHub release v1.1.300 (Latest); GitHub's own SHA-256 of every uploaded file equals the built one. Installing is the owner's step.

## Not verified

- Real torrents, trackers and file servers: the tests use peers, trackers and FTP and SFTP servers of their own on this PC.

## Stage-closure assessment

No consolidation stage is needed; the audit's maintenance issues stay open in the tracker.
