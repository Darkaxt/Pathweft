# Pathweft 1.1.306 verification — program-held TorBox groups (#1037)

Released source: `d29a3576` (`v1.1.306`). Astra 6.3 authorized this exact source. GitHub marked the release Latest after all eight uploaded assets matched their SHA-256 digests. The dispatcher and parity-document size findings remain on stage #889.

- Rust workspace and release service build passed. Downloads service: 577 checks, zero failures. The two-group fixture verified held single/group/bulk behavior, recovery after reload, exact member take, and owner demand surviving a different delayed program choice. The shared handoff fixture passed.
- .NET Debug, release publish and the package-check probe built. Settings passed 128 checks, including complete status for both groups, exactly one take of member 2, no resume, the second group still held, and the explicit one-leaf action. Downloads base/tree passed 90 and isolated Programs passed 142. Earlier Settings and base/tree fixture failures were corrected and rerun; production source was unchanged in those corrections.
- Exact-source package and corresponding-source checks passed. The packaged-source privacy scan read 1,571 outgoing lines with zero hits.
- No owner data, live queue, actual TorBox request or install was used. Whether the original caller sent or received acknowledgement of a choice remains unknown.

No consolidation stage is needed for this isolated repair.
