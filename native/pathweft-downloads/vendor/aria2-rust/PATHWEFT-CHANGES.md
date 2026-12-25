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
| `aria2-core/src/session/session_entry/options/lifecycle.rs` | Omitted `http-passwd` and `ftp-passwd` when writing session entries. | DL-22: `session.txt` must never store passwords. |
| `aria2-core/src/session/session_entry/options/network.rs` | Omitted `http-proxy-passwd`, `all-proxy-passwd`, `https-proxy-passwd`, and `ftp-proxy-passwd` when writing session entries. | DL-22: `session.txt` must never store passwords. |
| `aria2-core/src/http/auth.rs` | Required `http_passwd` / `ftp_passwd` to be `Some` when resolving CLI `http_user` / `ftp_user`. | DL-22: a restored download with `http-user` but no password must not send an empty password, so the site sign-ins module (DL-21) supplies it. |
| `aria2/src/app/session.rs` | A restored download takes `all-proxy`, `all-proxy-user`, `all-proxy-passwd` and `no-proxy` from the running engine's options instead of its session entry. | DL-20, DL-22: the entry has no password, and the proxy may have changed while the service was off. |
| `aria2-rpc/src/types/status.rs`, `aria2-rpc/src/handlers/status.rs`, `aria2/src/app/rpc_backend/query.rs` | `tellStatus` has `stopping: "true"` while a paused download still has running commands. | DL-20, DL-24, DL-26: resumed before that, it goes on with its old connections, so a changed proxy or option would not take effect. |
| `aria2-core/src/session/session_serialize_impl.rs` | An option of several lines is written as one line each and read back as one value. | DL-22: with two or more headers (or a bypass list) the second line was read as the address, and the download was lost at the next start. |
| `aria2-core/src/request/request_group_man/mod.rs` | The first id of a run comes from the clock instead of 1. | DL-16: ids repeated after a restart, so a new download got the notes and the source of an old one. |
| `aria2-core/src/engine/bittorrent/download/command/constructor.rs` | A resumed torrent takes the choice of files from its options when it changed. | DL-24: the choice of the first start stayed in force. |
| `aria2-core/src/engine/http/download_command/execute.rs` | A single-connection download sends its sign-in to the first address also when the HEAD request was sent on to another host. | DL-21: a protected link that leads to another host always failed with 401. |
| `aria2-core/src/request/request_group/options/from_strings.rs` | Headers are split at line breaks only. | DL-26: a header with a comma in its value was cut at the comma when a download was added or restored (issue 328). |
| `aria2-core/src/log.rs` | `h2` is logged from warnings up, like `hyper` and `reqwest`; the three equal filters are one function. | At debug level every packet of an HTTP/2 download was a line: about 25 MB a minute, which pushed everything else out of the log. |
| `aria2-core/src/filesystem/control_file.rs` | A checkpoint for a file over 4 GiB that was asked for as one piece uses 64 MiB pieces. | DL-40: a piece length is 32 bits, so such a file got no checkpoint at all, and its progress was guessed from its size on disk. |
| `aria2-core/src/engine/http/download_command/execute.rs` | The checkpoint is also written before space is reserved for a file that goes on without one; a full-size file without a checkpoint goes on from the session's progress. | DL-40: reserved space was taken for downloaded data, so the file was asked for from its end (416) or taken as finished. |
| `aria2-core/src/engine/http/sequential_download/download_flow.rs` | A 416 for an offset taken from the file's size starts the file from the beginning. | DL-40: such a download failed at every Resume. |
| `aria2-core/src/engine/http/download_command/execute.rs`, `aria2-core/src/engine/http/download_command/lifecycle.rs`, `aria2-core/src/engine/http/sequential_download/download_flow.rs` | A checkpoint of a file of another size than the one the address reports is dropped with its data, and the file starts from the beginning. | DL-37: the next mirror of a download can have another file; its bytes were put after those of the first. |
| `aria2-rpc/src/engine.rs` | Calls that change something wait on the fair mutex alone; the numbered tickets in front of it are gone. | DL-41: a caller that went away while it waited never passed its number on, so every later change waited for ever. |
| `aria2-core/src/log.rs` | The log file is written by a thread of its own (`in_background`), ended with `close`. | DL-42: every thread wrote it under one lock, so one write that waited for the disk stopped the whole service. |
