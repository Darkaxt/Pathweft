# SESSION release verification (docs/DOWNLOADS-LIST.md), 2026-12-29

Release 1.1.296 (v1.1.296 = 89f4a66).

## Audit

Audited by gpt-6.3-astra at 76204b57: AUTHORIZE (11 findings fixed or ruled on over two rounds, 0 declined; deferred #744, #747)

## Tested

- Downloads service and engine at release settings: 704 tests, all passed, among them 36 downloads of one torrent with 14,000 files.
- The app: settings scenario 69 of 69 and full scenario 256 of 256, with a debug build of the same window code.
- Downloads scenario with the new service: 307 checks, all passed.
- Release build and the packaged checks: passed.

## Delivery

GitHub release v1.1.296 (Latest); GitHub's own SHA-256 of every uploaded file equals the built one. Installing is the owner's step.

## Not verified

- The real list with the large torrent: the checks use a made-up one of that size.

## Stage-closure assessment

No consolidation stage is needed; the audit's maintenance issues stay open in the tracker.
