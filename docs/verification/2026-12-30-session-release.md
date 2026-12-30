# SESSION release verification (docs/DOWNLOADS-LIST.md), 2026-12-30

Release 1.1.297 (v1.1.297 = c78ae0f).

## Audit

Audited by gpt-6.3-astra at 800993fb: AUTHORIZE (over nine rounds; all findings of this release fixed, 0 declined; older faults #790 to #794 deferred to #729)

## Tested

- Service and engine, all tests with the release settings on the audited source: service 399, aria2 192 (1 ignored), aria2-core 3768 (1 ignored), aria2-rpc 165, doc tests; no failure. Without BitTorrent: aria2 135, aria2-core 2757.
- Release build of the service: pathweft-downloadd.exe, SHA-256 A9B759D108D8C39A891311DBB1F4AC2E973E314AF2C2763A1AE731324EFE94A7.
- App, debug build of the same product source: settings 106, browse-120 55, no failure.
- Downloads scenarios with the released service, on this PC with local servers and made-up torrents: base, folders, links, hosts and mirrors 115; details, at once, blocked, options and unpack 65; programs and mega 128. In the first run of the last group one check failed because it still expected a second download of a running torrent to start at once; it now checks that the download waits and then starts by itself, a test-only commit after the release.
- Memory and writes with a made-up session of 610 MB and 36 downloads of one torrent: the new session is 26,568 bytes; a save takes 19.6 ms the first time and 4.3 ms after that; changing the old list over took 11.8 s with a peak of 1,248 MB (one run).
- Package: the finished package's own checks, 2492 passed, none failed; GitHub reports for every file the hash of the built one.
- Made-up only: the torrents that wait for a choice, the programs' requests, the Mega account's limit. None was tried with a real torrent or a real account.

## Delivery

GitHub release v1.1.297 (Latest); GitHub's own SHA-256 of every uploaded file equals the built one. Installing is the owner's step.

## Not verified

- The real list with the large torrent: the checks use a made-up one of that size.

## Stage-closure assessment

No consolidation stage is needed; the audit's maintenance issues stay open in the tracker.
