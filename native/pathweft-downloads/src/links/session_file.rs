//! Filters aria2's session.txt against links.json before the engine starts (#463).
//! Drops entries whose GID is already in `replaced`, and for `moving` {old: to} drops `old`
//! only when `to` is present in the session file as well.

use serde::Deserialize;
use std::collections::{BTreeMap, BTreeSet, HashSet};
use std::path::Path;

#[derive(Deserialize)]
struct Pending {
    #[serde(default)]
    replaced: BTreeSet<String>,
    #[serde(default)]
    moving: BTreeMap<String, MovingEntry>,
}

#[derive(Deserialize)]
struct MovingEntry {
    to: String,
}

/// Filters `<downloads_dir>/session.txt` in place (atomically) using `<downloads_dir>/links.json`.
/// Anything that cannot be read or parsed is left untouched.
pub fn filter_session(downloads_dir: &Path) {
    let links_path = downloads_dir.join("links.json");
    let session_path = downloads_dir.join("session.txt");
    let Ok(links_raw) = std::fs::read(&links_path) else { return };
    let Ok(pending) = serde_json::from_slice::<Pending>(&links_raw) else { return };
    if pending.replaced.is_empty() && pending.moving.is_empty() {
        return;
    }
    let Ok(session_raw) = std::fs::read_to_string(&session_path) else { return };
    let Some(filtered) = filter_session_text(&session_raw, &pending.replaced, &pending.moving) else {
        return;
    };
    let tmp = session_path.with_extension(format!(
        "txt.{}.{}.tmp",
        std::process::id(),
        hex::encode(rand::random::<[u8; 4]>())
    ));
    if let Err(e) = std::fs::write(&tmp, filtered.as_bytes()) {
        tracing::warn!("Could not write temporary session file: {e}");
        return;
    }
    if let Err(e) = std::fs::rename(&tmp, &session_path) {
        let _ = std::fs::remove_file(&tmp);
        tracing::warn!("Could not replace session.txt: {e}");
    }
}

/// Returns `Some(new_text)` when at least one block was dropped, `None` when nothing changed.
fn filter_session_text(
    text: &str,
    replaced: &BTreeSet<String>,
    moving: &BTreeMap<String, MovingEntry>,
) -> Option<String> {
    let blocks = split_blocks(text);
    if blocks.is_empty() {
        return None;
    }
    let present: HashSet<String> = blocks
        .iter()
        .filter_map(|b| block_gid(b))
        .collect();

    let mut drop_gids: HashSet<String> = replaced
        .iter()
        .map(|g| g.to_ascii_lowercase())
        .collect();
    for (old, m) in moving {
        if present.contains(&m.to.to_ascii_lowercase()) {
            drop_gids.insert(old.to_ascii_lowercase());
        }
    }
    if drop_gids.is_empty() {
        return None;
    }

    let mut kept = Vec::with_capacity(blocks.len());
    let mut dropped_any = false;
    for block in blocks {
        if block_gid(block).is_some_and(|g| drop_gids.contains(&g)) {
            dropped_any = true;
        } else {
            kept.push(block);
        }
    }
    if !dropped_any {
        return None;
    }
    if kept.is_empty() {
        return Some(String::new());
    }
    let mut out = kept.join("\n\n");
    out.push('\n');
    Some(out)
}

/// Splits a session file into non-empty blocks separated by blank lines.
fn split_blocks(text: &str) -> Vec<&str> {
    let mut blocks = Vec::new();
    let mut start: Option<usize> = None;
    let mut end: usize = 0;
    let mut offset = 0;
    for raw_line in text.split_inclusive('\n') {
        let line = raw_line.trim_end_matches(['\r', '\n']);
        if line.trim().is_empty() {
            if let Some(s) = start.take() {
                blocks.push(text[s..end].trim_end_matches(['\r', '\n']));
            }
        } else {
            if start.is_none() {
                start = Some(offset);
            }
            end = offset + raw_line.len();
        }
        offset += raw_line.len();
    }
    if let Some(s) = start {
        blocks.push(text[s..end].trim_end_matches(['\r', '\n']));
    }
    blocks
}

/// Extracts the 16-hex-digit GID (lowercased) from a session block, if present.
fn block_gid(block: &str) -> Option<String> {
    for line in block.lines().skip(1) {
        let line = line.trim_end_matches('\r');
        if let Some(rest) = line.strip_prefix(" GID=").or_else(|| line.strip_prefix("\tGID=")) {
            let gid = rest.trim();
            if gid.len() == 16 && gid.bytes().all(|b| b.is_ascii_hexdigit()) {
                return Some(gid.to_ascii_lowercase());
            }
        }
    }
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    const SAMPLE: &str = "\
https://a.example/old.bin
 GID=0000010000000001
 TOTAL_LENGTH=100
 COMPLETED_LENGTH=0
 STATUS=error

https://a.example/moving-with-new.bin
 GID=0000010000000002
 STATUS=error

https://a.example/new.bin
 GID=0000010000000003
 STATUS=waiting

https://a.example/moving-alone.bin
 GID=0000010000000004
 STATUS=error

unparseable block without gid
 some=line
";

    #[test]
    fn filters_replaced_and_moving_entries_correctly() {
        let replaced = BTreeSet::from(["0000010000000001".to_string()]);
        let moving = BTreeMap::from([
            ("0000010000000002".to_string(), MovingEntry { to: "0000010000000003".to_string() }),
            ("0000010000000004".to_string(), MovingEntry { to: "0000010000000099".to_string() }),
        ]);
        let out = filter_session_text(SAMPLE, &replaced, &moving).expect("should drop two entries");
        assert!(!out.contains("0000010000000001"), "replaced entry must be dropped");
        assert!(!out.contains("0000010000000002"), "moving old entry must be dropped when successor is present");
        assert!(out.contains("0000010000000003"), "successor must stay");
        assert!(out.contains("0000010000000004"), "moving old entry must stay when successor is absent");
        assert!(out.contains("unparseable block without gid"), "unparseable block must stay");
    }

    #[test]
    fn filter_session_rewrites_file_atomically_on_disk() {
        let dir = std::env::temp_dir().join(format!("pathweft-sess-{}", hex::encode(rand::random::<[u8; 6]>())));
        std::fs::create_dir_all(&dir).unwrap();
        std::fs::write(dir.join("session.txt"), SAMPLE).unwrap();
        std::fs::write(
            dir.join("links.json"),
            r#"{"replaced":["0000010000000001"],"moving":{"0000010000000002":{"to":"0000010000000003","since":1}}}"#,
        ).unwrap();
        filter_session(&dir);
        let after = std::fs::read_to_string(dir.join("session.txt")).unwrap();
        assert!(!after.contains("0000010000000001") && !after.contains("0000010000000002"));
        assert!(after.contains("0000010000000003") && after.contains("0000010000000004"));
        let _ = std::fs::remove_dir_all(&dir);
    }
}
