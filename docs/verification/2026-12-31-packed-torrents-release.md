# Release verification: a torrent that TorBox keeps as one packed archive (issue 1016), 2026-12-31

Release 1.1.302 (v1.1.302 = 08bf4fb).

## Audit

Audit deferred to 20270103T080500Z: quota

## Tested

- Rust workspace: 565 downloads service checks passed, including cached and fresh TorBox packs, ordinary ZIP torrents, permissions, and a real local torrent swarm with 15,000 members. Only the selected member was written, with the expected bytes. The release-profile download service tests and build also passed.
- Isolated Programs and Mega scenarios: 168 passed, 0 failed. A previous broad combined invocation had five-second failures in those checks; they did not recur in the isolated run.
- Settings scenario at the release source: 119 passed. Full status with a synthetic 15,000-member RPC fixture returned `complete: true`, all members in `choose_files`, and matching names, paths, sizes and numbers. Change take returned only number 8000, with no error.
- Gated .NET Debug build, release publish and packaged-checks probe completed. Final package/source verification and asset hashes were checked before publication.

## Delivery

GitHub release v1.1.302 (Latest); GitHub's own SHA-256 of every uploaded file equals the built one. Installing is the owner's step.

## Not verified

- Real torrents, trackers and file servers: the tests use peers, trackers and FTP and SFTP servers of their own on this PC.

## Stage-closure assessment

No consolidation stage is needed; the audit's maintenance issues stay open in the tracker.
