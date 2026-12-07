# Vendored crates

`blend-dna`, `blend-scene` and `blend-eval` are copied unchanged from
https://github.com/alexngai/blend-viewer at commit
300017a57b8344663e3986dea9da1940063afa7e (`crates/<name>`), licensed
MIT OR Apache-2.0 (see LICENSE-MIT and LICENSE-APACHE in this folder).

Only these native Rust crates are used. The project's web viewer, WASM
bindings and CLI are not part of Pathweft.

To update: copy the three `crates/<name>` folders from a newer upstream
commit over these, update the commit above, run `cargo generate-lockfile`
and the converter's tests through the Rust build gate.
