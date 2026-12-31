# Release verification: speed and polish of the older lists, download repairs and postponed audit findings (issue 729), 2026-12-31

Release 1.1.301 (v1.1.301 = b5839f1).

## Audit

Audited by gpt-6.3-astra at b5839f1c: AUTHORIZE for issue 729 and for issue 733 (over twelve rounds; every blocker fixed, 0 declined). Deferred to #889: the points LATE-1 to LATE-50 there; #1009, #959 and #961 to #965 are repairs of their own before it.

## Tested

- Service and engine, all tests with the release settings on the released native source: service 557, aria2 267 (1 ignored), aria2-core 3869 (1 ignored), aria2-rpc 165, whole-engine tests 34, documentation examples 60 (27 ignored); no failure.
- Release build of the service: pathweft-downloadd.exe, SHA-256 043EB8100D4374B3F5FBAC7D1717A67DC44C012C6C7CCD750C85442D01597D17. Release build of the hardware service: SHA-256 13CF4EE63DBE95FEEABB263A8C3B7AFB93732AC9E03EB77793D1E80CC39E8F2A.
- App, debug build of the same source: settings 117, performance timeline with exit and editor 170, no failure.
- Downloads scenarios with the released service, on this PC with local servers, a made-up TorBox and made-up torrents (made-up only): all thirteen parts, the torrent list included, 115, 108 and 168 passed, no failure.
- Package: the finished package's own checks, 2492 passed, none failed; GitHub reports for every file the hash of the built one.
- Cooler and fans scenario with the released hardware service and made-up devices: 773, no failure.

## Delivery

GitHub release v1.1.301 (Latest); GitHub's own SHA-256 of every uploaded file equals the built one. Installing is the owner's step.

## Not verified

- Real torrents, trackers and file servers: the tests use peers, trackers and FTP and SFTP servers of their own on this PC.

## Stage-closure assessment

No consolidation stage is needed; the audit's maintenance issues stay open in the tracker.
