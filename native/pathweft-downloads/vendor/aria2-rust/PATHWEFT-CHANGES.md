# Pathweft changes to vendored aria2-rust

Base: `https://github.com/balovess/aria2_rust` at commit `2fc9ecef50` (release `0.3.15`).

Every change made to files under `native/pathweft-downloads/vendor/aria2-rust/` is recorded here so
`scripts/update-aria2-rust.py` can detect upstream collisions when updating the vendored tree.

| File | What | Why |
| --- | --- | --- |
| `aria2/Cargo.toml` | Removed `[[test]]` entries (`test_rpc_api_compatibility`, `test_rpc_bt_live_snapshots`, `test_cli_options`, `test_config_file`, `test_rpc_notifications`). | Integration `tests/` directory is dropped during vendoring. |
| `aria2-core/Cargo.toml` | Removed all `[[bench]]` entries. | `benches/` directory is dropped during vendoring. |
| `aria2-protocol/Cargo.toml` | Removed `[[bench]]` entries (`protocol_bench`, `bitfield_bench`). | `benches/` directory is dropped during vendoring. |
| `aria2-rpc/Cargo.toml` | Removed `[[bench]]` entry (`rpc_bench`). | `benches/` directory is dropped during vendoring. |
| `aria2/src/app/mod.rs` | Removed the `update_check::spawn(interval_days)` block in `App::run`. | DL-01: the upstream self-update path and its update helper must never be reachable from `pathweft-downloadd`. |
| `aria2-protocol/src/socks.rs` | Rewrote the `0x02 if let Some(..) = credentials` match guard as a nested match. | `if let` guards are not stable on the build gate's Rust 1.94; behaviour unchanged. |
