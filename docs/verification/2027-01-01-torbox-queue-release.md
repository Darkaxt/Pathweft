# Pathweft 1.1.304 verification — TorBox queue reconciliation (#1021)

Released source: `45d419f3` (`v1.1.304`). Astra 6.3 authorized this exact source after the six audit findings were corrected. GitHub marked the release Latest after all eight uploaded assets matched their SHA-256 digests.

- The Rust workspace run passed 572 downloads-service tests, including all seven TorBox polling regressions. One direct local magnet-join fixture timed out waiting for both members; the exact failed case passed in isolation on unchanged source. The release service build passed.
- .NET Debug, release publish and the package-check probe built successfully. Synthetic Settings passed 122 checks and Downloads passed 208 checks.
- Exact-source package and corresponding-source verification passed. The packaged-source privacy scan read 1,510 outgoing lines with zero hits.
- Offline fixtures cover torrent and web queue errors, incomplete lists, retry delays, visible siblings, restored job identity, reliable absence, and no duplicate creates after ambiguous responses. No live TorBox traffic, queue changes, account access, installation, or retry of existing failed jobs occurred. The cause of the originally reported live rows remains unverified.

No consolidation stage is needed for this isolated repair.
