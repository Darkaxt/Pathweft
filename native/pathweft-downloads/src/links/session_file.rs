//! Filters aria2's session.txt against links.json before the engine starts (#463).
//! Drops entries whose GID is already in `replaced`, and for `moving` {old: to} drops `old`
//! only when `to` is present in the session file as well or has finished (#492); then `to` goes too, unless it is a torrent, which goes on seeding. A download whose hand-over was cut short after its finish was noted goes too (#485).

use serde::Deserialize;
use std::collections::{BTreeMap, BTreeSet, HashSet};
use std::path::Path;
use std::time::{Duration, Instant};

#[derive(Deserialize)]
struct Pending {
    #[serde(default)]
    replaced: BTreeSet<String>,
    #[serde(default)]
    moving: BTreeMap<String, MovingEntry>,
    #[serde(default)]
    jobs: Vec<Waiting>,
}

#[derive(Deserialize)]
struct Waiting {
    #[serde(default)]
    step: super::Step,
    #[serde(default)]
    gid: String,
}

#[derive(Deserialize)]
struct MovingEntry {
    to: String,
}

/// Filters `<downloads_dir>/session.txt` in place (atomically) using `<downloads_dir>/links.json`.
/// A file another program holds is waited for. When that does not end, the engine must not start: it would run a download and the one
/// that took over from it side by side (#463).
pub fn filter_session(downloads_dir: &Path) -> Result<(), String> {
    patiently(Duration::from_secs(5), || filter_once(downloads_dir))
}

/// What the file holds, None when there is none.
pub(super) fn read_there(path: &Path) -> Result<Option<Vec<u8>>, String> {
    patiently(Duration::from_secs(5), || read_once(path))
}

fn patiently<T>(most: Duration, mut attempt: impl FnMut() -> Result<T, String>) -> Result<T, String> {
    let since = Instant::now();
    loop {
        match attempt() {
            Err(_) if since.elapsed() < most => std::thread::sleep(Duration::from_millis(250)),
            done => return done,
        }
    }
}

pub(super) fn read_once(path: &Path) -> Result<Option<Vec<u8>>, String> {
    match std::fs::read(path) {
        Ok(raw) => Ok(Some(raw)),
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(None),
        Err(e) => Err(format!("Could not read {}: {e}", path.display())),
    }
}

fn filter_once(downloads_dir: &Path) -> Result<(), String> {
    let session_path = downloads_dir.join("session.txt");
    let links_raw = read_once(&downloads_dir.join("links.json"))?;
    // Read also when nothing is to be taken out: an engine that cannot read it starts with an empty list and saves that over it (#481).
    let Some(session_raw) = read_once(&session_path)? else { return Ok(()) };
    let Some(links_raw) = links_raw else { return Ok(()) };
    // A damaged list is set aside when it is opened: what it knew is lost, and waiting does not bring it back.
    let Ok(mut pending) = serde_json::from_slice::<Pending>(&links_raw) else { return Ok(()) };
    // Only these: a torrent that still seeds is noted as finished as well and goes on.
    let adding: Vec<String> = pending.jobs.into_iter().filter(|j| j.step == super::Step::Adding && !j.gid.is_empty()).map(|j| j.gid).collect();
    // The engine reads nothing from a file that is no text.
    let Ok(session_raw) = String::from_utf8(session_raw) else { return Ok(()) };
    if !adding.is_empty() || !pending.moving.is_empty() {
        let finished = super::finished::saved_ids(downloads_dir)?;
        pending.replaced.extend(adding.into_iter().filter(|g| finished.contains(g)));
        let files: HashSet<String> = split_blocks(&session_raw).into_iter().filter(|b| is_web(b)).filter_map(block_gid).collect();
        for (old, m) in pending.moving.iter().filter(|(_, m)| finished.contains(&m.to)) {
            pending.replaced.insert(old.clone());
            if files.contains(&m.to.to_ascii_lowercase()) {
                pending.replaced.insert(m.to.clone());
            }
        }
    }
    if pending.replaced.is_empty() && pending.moving.is_empty() {
        return Ok(());
    }
    let Some(filtered) = filter_session_text(&session_raw, &pending.replaced, &pending.moving) else {
        return Ok(());
    };
    let tmp = session_path.with_extension(format!(
        "txt.{}.{}.tmp",
        std::process::id(),
        hex::encode(rand::random::<[u8; 4]>())
    ));
    if let Err(e) = std::fs::write(&tmp, filtered.as_bytes()) {
        let _ = std::fs::remove_file(&tmp);
        return Err(format!("Could not write beside {}: {e}", session_path.display()));
    }
    std::fs::rename(&tmp, &session_path).map_err(|e| {
        let _ = std::fs::remove_file(&tmp);
        format!("Could not replace {}: {e}", session_path.display())
    })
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

/// The download a torrent of a link list belongs to. The entry itself has the address and the GID of its description.
const PAYLOAD: &str = "aria2-rust-payload-gid";

/// A plain file from the web. A torrent of a link list starts with a web address too, that of its description (#790).
fn is_web(block: &str) -> bool {
    let first = block.trim_start().to_ascii_lowercase();
    ["http://", "https://", "ftp://", "sftp://"].iter().any(|s| first.starts_with(s)) && !is_torrent(block)
}

fn is_torrent(block: &str) -> bool {
    [PAYLOAD, "aria2-rust-bt-metadata-ref", "aria2-rust-bt-metadata-data", "INFO_HASH"].iter().any(|name| value(block, name).is_some())
}

/// What the entry says under this name, None when nothing.
fn value<'a>(block: &'a str, name: &str) -> Option<&'a str> {
    let told = |line: &'a str| line.strip_prefix([' ', '\t'])?.strip_prefix(name)?.strip_prefix('=');
    block.lines().skip(1).find_map(told).map(str::trim).filter(|v| !v.is_empty())
}

/// The 16-hex-digit GID (lowercased) the download of this entry has in the lists of the service, if there is one.
fn block_gid(block: &str) -> Option<String> {
    let gid = value(block, PAYLOAD).or_else(|| value(block, "GID"))?;
    (gid.len() == 16 && gid.bytes().all(|b| b.is_ascii_hexdigit())).then(|| gid.to_ascii_lowercase())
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
    fn filters_entry_with_bt_metadata_ref() {
        let sample = "\
magnet:?xt=urn:btih:0000000000000000000000000000000000000001
 GID=0000010000000011
 aria2-rust-bt-metadata-ref=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa
 STATUS=waiting

magnet:?xt=urn:btih:0000000000000000000000000000000000000002
 GID=0000010000000012
 aria2-rust-bt-metadata-ref=bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb
 STATUS=waiting
";
        let replaced = BTreeSet::from(["0000010000000011".to_string()]);
        let out = filter_session_text(sample, &replaced, &BTreeMap::new()).expect("should drop one");
        assert!(!out.contains("0000010000000011"));
        assert!(!out.contains("aaaa"));
        assert!(out.contains("0000010000000012"));
        assert!(out.contains("aria2-rust-bt-metadata-ref=bbbb"));
    }

    #[test]
    fn a_saved_list_that_cannot_be_read_holds_up_the_start_also_with_nothing_to_take_out() {
        use std::os::windows::fs::OpenOptionsExt;
        let dir = std::env::temp_dir().join(format!("pathweft-sess-{}", hex::encode(rand::random::<[u8; 6]>())));
        std::fs::create_dir_all(&dir).unwrap();
        std::fs::write(dir.join("session.txt"), SAMPLE).unwrap();
        for links in [None, Some("{}")] {
            if let Some(links) = links {
                std::fs::write(dir.join("links.json"), links).unwrap();
            }
            let held = std::fs::OpenOptions::new().read(true).share_mode(0).open(dir.join("session.txt")).unwrap();
            assert!(patiently(Duration::from_millis(300), || filter_once(&dir)).is_err());
            drop(held);
            filter_session(&dir).unwrap();
        }
        assert_eq!(std::fs::read_to_string(dir.join("session.txt")).unwrap(), SAMPLE);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn what_finished_while_it_was_handed_over_does_not_run_again() {
        use std::os::windows::fs::OpenOptionsExt;
        let dir = std::env::temp_dir().join(format!("pathweft-sess-{}", hex::encode(rand::random::<[u8; 6]>())));
        std::fs::create_dir_all(&dir).unwrap();
        std::fs::write(dir.join("session.txt"), SAMPLE).unwrap();
        std::fs::write(dir.join("links.json"), r#"{"jobs":[{"step":"adding","gid":"0000010000000001"},{"step":"adding","gid":"0000010000000002"},{"step":"waiting","gid":""}],"moving":{"0000010000000004":{"to":"0000010000000099","since":1}}}"#).unwrap();
        let done = |gid: &str| serde_json::json!({ "time": 1, "name": "f", "size": 1, "dir": "D:/Out", "gid": gid });
        std::fs::write(dir.join("finished.json"), serde_json::json!([done("0000010000000001"), done("0000010000000003"), done("0000010000000099")]).to_string()).unwrap();
        let held = std::fs::OpenOptions::new().read(true).share_mode(0).open(dir.join("finished.json")).unwrap();
        assert!(patiently(Duration::from_millis(300), || filter_once(&dir)).is_err(), "not read is not unfinished");
        drop(held);
        filter_session(&dir).unwrap();
        let after = std::fs::read_to_string(dir.join("session.txt")).unwrap();
        assert!(!after.contains("0000010000000001") && !after.contains("0000010000000004"), "{after}");
        assert!(after.contains("0000010000000002") && after.contains("0000010000000003"), "{after}");
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn both_ids_of_a_move_that_finished_go_but_a_seeding_torrent_stays() {
        let dir = std::env::temp_dir().join(format!("pathweft-sess-{}", hex::encode(rand::random::<[u8; 6]>())));
        std::fs::create_dir_all(&dir).unwrap();
        let magnet = |gid: &str| format!("\nmagnet:?xt=urn:btih:00\n GID={gid}\n");
        std::fs::write(dir.join("session.txt"), format!("{SAMPLE}{}{}", magnet("0000010000000006"), magnet("0000010000000007"))).unwrap();
        std::fs::write(dir.join("links.json"), r#"{"moving":{"0000010000000002":{"to":"0000010000000003"},"0000010000000006":{"to":"0000010000000007"}}}"#).unwrap();
        let done = |gid: &str| serde_json::json!({ "time": 1, "name": "f", "size": 1, "dir": "D:/Out", "gid": gid });
        std::fs::write(dir.join("finished.json"), serde_json::json!([done("0000010000000003"), done("0000010000000007")]).to_string()).unwrap();
        filter_session(&dir).unwrap();
        let after = std::fs::read_to_string(dir.join("session.txt")).unwrap();
        for (gid, there) in [("1", true), ("2", false), ("3", false), ("6", false), ("7", true)] {
            assert_eq!(after.contains(&format!("000001000000000{gid}")), there, "{gid}: {after}");
        }
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn a_seeding_torrent_of_a_link_list_is_no_plain_file() {
        let dir = std::env::temp_dir().join(format!("pathweft-sess-{}", hex::encode(rand::random::<[u8; 6]>())));
        std::fs::create_dir_all(&dir).unwrap();
        // As the engine writes them: the address and the GID of the description first; a restored one has only its description or its hash.
        let of = |gid: &str, more: &str| format!("https://a.example/{gid}\n GID={gid}\n{more} STATUS=active\n INFO_HASH=\n\n");
        let graph = of("00000100000000a2", " aria2-rust-payload-gid=0000010000000002\n aria2-rust-metadata-uri=https://a.example/x.torrent\n");
        let known = of("0000010000000004", " aria2-rust-bt-metadata-ref=aaaa\n");
        let hashed = of("0000010000000006", "").replace("INFO_HASH=", "INFO_HASH=0000000000000000000000000000000000000001");
        let plain = of("0000010000000008", "");
        let failed: String = ["1", "3", "5", "7"].iter().map(|n| of(&format!("000001000000000{n}"), "")).collect();
        std::fs::write(dir.join("session.txt"), format!("{failed}{graph}{known}{hashed}{plain}")).unwrap();
        let id = |n: usize| format!("000001000000000{n}");
        let moving: serde_json::Map<String, serde_json::Value> = [1, 3, 5, 7].map(|n| (id(n), serde_json::json!({ "to": id(n + 1) }))).into_iter().collect();
        std::fs::write(dir.join("links.json"), serde_json::json!({ "moving": moving }).to_string()).unwrap();
        let done = [2, 4, 6, 8].map(|n| serde_json::json!({ "time": 1, "name": "f", "size": 1, "dir": "D:/Out", "gid": id(n) }));
        std::fs::write(dir.join("finished.json"), serde_json::json!(done).to_string()).unwrap();
        filter_session(&dir).unwrap();
        let after = std::fs::read_to_string(dir.join("session.txt")).unwrap();
        for n in 1..=8 {
            assert_eq!(after.contains(&format!("={}\n", id(n))), [2, 4, 6].contains(&n), "{n}: {after}");
        }
        // Not finished yet, it is known by the download it belongs to and not by its description.
        std::fs::write(dir.join("session.txt"), format!("{}{graph}", of(&id(1), ""))).unwrap();
        std::fs::write(dir.join("finished.json"), "[]").unwrap();
        filter_session(&dir).unwrap();
        let after = std::fs::read_to_string(dir.join("session.txt")).unwrap();
        assert!(after.contains(&id(2)) && !after.contains(&id(1)), "{after}");
        let _ = std::fs::remove_dir_all(&dir);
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
        {
            // Readable, but it may not be replaced: the engine must not get the old list.
            use std::os::windows::fs::OpenOptionsExt;
            let held = std::fs::OpenOptions::new().read(true).share_mode(1).open(dir.join("session.txt")).unwrap();
            assert!(patiently(Duration::from_millis(300), || filter_once(&dir)).is_err());
            drop(held);
            assert_eq!(std::fs::read_to_string(dir.join("session.txt")).unwrap(), SAMPLE);
            assert_eq!(std::fs::read_dir(&dir).unwrap().count(), 2, "nothing is left beside it");
        }
        filter_session(&dir).unwrap();
        let after = std::fs::read_to_string(dir.join("session.txt")).unwrap();
        assert!(!after.contains("0000010000000001") && !after.contains("0000010000000002"));
        assert!(after.contains("0000010000000003") && after.contains("0000010000000004"));
        std::fs::remove_file(dir.join("session.txt")).unwrap();
        assert!(filter_session(&dir).is_ok(), "a first start has no file");
        let _ = std::fs::remove_dir_all(&dir);
    }
}
