# Release verification: programs use TorBox by themselves, private torrents stay private (issues 854 and 856), 2026-12-30

Release 1.1.299 (v1.1.299 = af79d28).

## Audit

Audited by gpt-6.3-astra at 003c0131: AUTHORIZE (over three rounds; 6 findings of this release fixed, 0 declined). Deferred: #868 and #871 to the next repair, 1.1.300; #857, #864 to #867, #869, #870 and #873 to #875 to #729.

## Tested

- Service and engine, all tests with the release settings on the released native source: service 421, aria2 195 (1 ignored), aria2-core 3775 (1 ignored), aria2-rpc 165, whole-engine tests 21 for torrents without data and 5 for short last pieces; no failure.
- Release build of the service: pathweft-downloadd.exe, SHA-256 4D1436B3DF86952C5B4F874921AF9C2FA5DC5F32605F12269EC14D378FDCD2CC.
- App, debug build of the same source: settings 106, no failure.
- Downloads scenarios with the released service, on this PC with local servers, a made-up TorBox and made-up torrents: all twelve parts. In the first run two checks failed through the checks themselves: a made-up engine that knew only its own three downloads, and one that read the list once while a torrent started again and so still saw the download before it. Both were corrected (d07a69e3, only files of the checks, committed after the release) and their parts repeated on the same program source: 66 and 139 passed, no failure; the other parts 115, no failure.
- Package: the finished package's own checks, 2492 passed, none failed; GitHub reports for every file the hash of the built one.

## Delivery

GitHub release v1.1.299 (Latest); GitHub's own SHA-256 of every uploaded file equals the built one. Installing is the owner's step.

## Not verified

- The real TorBox and real torrents: the tests use a made-up TorBox, and peers and trackers of their own on this PC.

## Stage-closure assessment

No consolidation stage is needed; the audit's maintenance issues stay open in the tracker.
