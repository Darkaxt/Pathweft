# Pathweft 1.1.308 verification — saved TorBox job recovery

[Released as Latest](https://github.com/Darkaxt/Pathweft/releases/tag/v1.1.308) from `baffd18c928e9b22ae8869a76524d18bf66699fc`, authorized at that exact commit by Astra 6.3. All eight uploaded assets matched their local SHA-256 digests before publication.

- The Rust workspace and release-service build passed, including all 592 downloads-service tests. Offline fixtures passed for saved torrent and web recovery, queue-only and conflicting evidence, learned identity stability after reopening, shared claims and holds, direct and program Resume, provider cooldown, unchanged observations and retry after a save failure. The ordinary new-submission control still sends. Reappearance does not create, fetch, fall back or start held members.
- Windows Debug, release publish and the package-check probe built. Isolated Settings passed 158 checks, including held-only and mixed Resume wording and no change to other reviewed actions. Downloads base/tree passed 90 checks; Programs passed 142 checks. All completed with verified process-tree exits.
- Exact-source packaging and corresponding-source checks passed. Both packaged receipts reported success, with no failed checks. The outgoing commit and source archive scan read 1,518 lines with zero hits.
- No installation, live account, existing orders or owner data were accessed or changed. Older records without reliable identity, including already-dissolved shared groups, cannot be reconstructed by this repair.

The release fixes #1047, #1057–#1061 and #1063. Ordinary polling identity hardening, test-module consolidation and persistence of recovery cooldowns across reopen (#1062, #1064 and #1065) are assigned to stage #889.
