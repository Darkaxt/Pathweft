//! When each file finished (DL-39): kept here because the engine forgets it at its next start.

use super::mirrors::folder_and_name;
use super::{Links, now};
use crate::modules::write_json_atomic;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::path::{Path, PathBuf};
use std::sync::{Mutex, MutexGuard};

const KEPT: usize = 1000;

#[derive(Debug, Clone, Serialize, Deserialize)]
struct Finish {
    /// Seconds since 1970.
    time: u64,
    name: String,
    size: u64,
    dir: PathBuf,
    gid: String,
}

#[derive(Default)]
struct State {
    list: Vec<Finish>,
    /// The engine's counts when its list was last read.
    counts: String,
}

pub(super) struct Finished {
    file: PathBuf,
    state: Mutex<State>,
}

/// What finished, when this row of the engine's list is such a one. A torrent still seeding has its files.
fn finish(d: &Value, time: u64) -> Option<Finish> {
    let torrent = d.get("infoHash").is_some();
    if d["status"] != "complete" && !(torrent && d["seeder"] == "true") {
        return None;
    }
    // A magnet's metadata or a .torrent file that became a download of its own.
    if d["followedBy"].as_array().is_some_and(|f| !f.is_empty()) {
        return None;
    }
    let (folder, file) = folder_and_name(d)?;
    let torrent_name = d["bittorrent"]["info"]["name"].as_str().filter(|n| !n.is_empty());
    if torrent && torrent_name.is_none() || file.starts_with("[METADATA]") {
        return None;
    }
    let dir = if torrent { d["dir"].as_str().map(PathBuf::from).unwrap_or(folder) } else { folder };
    Some(Finish {
        time,
        name: torrent_name.map_or(file, str::to_string),
        size: d["totalLength"].as_str().and_then(|n| n.parse().ok()).unwrap_or(0),
        dir,
        gid: d["gid"].as_str()?.into(),
    })
}

impl State {
    /// A torrent that goes on seeding after a restart has a new id but finished only once.
    fn note(&mut self, f: Finish, torrent: bool) -> bool {
        let known = self.list.iter().any(|k| k.gid == f.gid || torrent && k.name == f.name && k.dir == f.dir && k.size == f.size);
        if !known {
            self.list.push(f);
            let over = self.list.len().saturating_sub(KEPT);
            self.list.drain(..over);
        }
        !known
    }
}

impl Finished {
    pub fn open(dir: &Path) -> Self {
        let file = dir.join("finished.json");
        let list = std::fs::read(&file).ok().and_then(|raw| serde_json::from_slice(&raw).ok()).unwrap_or_default();
        Self { file, state: Mutex::new(State { list, counts: String::new() }) }
    }

    fn state(&self) -> MutexGuard<'_, State> {
        self.state.lock().unwrap_or_else(|e| e.into_inner())
    }
}

impl Links {
    pub(super) async fn follow_finished(&self) {
        let Ok(stat) = self.rpc.get_global_stat().await else { return };
        let count = |n: &str| stat[n].as_str().unwrap_or("").to_string();
        let counts = ["numActive", "numWaiting", "numStopped", "numStoppedTotal"].map(count).join(":");
        let mut rows = Vec::new();
        if self.finished.state().counts != counts {
            let Ok(stopped) = self.rpc.tell_stopped_all().await else { return };
            rows = stopped;
            self.finished.state().counts = counts;
        }
        // A torrent changes no count when it goes from downloading to seeding.
        if count("numActive") != "0" {
            rows.extend(self.rpc.tell_active().await.unwrap_or_default());
        }
        let at = now();
        let mut new = false;
        for d in &rows {
            let Some(f) = finish(d, at) else { continue };
            // A page that came in place of the file is taken away again.
            if self.store().downloads.get(&f.gid).is_some_and(|h| !h.settled() && h.not_the_file(f.size)) {
                self.finished.state().counts.clear();
                continue;
            }
            new |= self.finished.state().note(f, d.get("infoHash").is_some());
        }
        if new {
            let list = self.finished.state().list.clone();
            if let Err(e) = write_json_atomic(&self.finished.file, &list) {
                tracing::warn!("{e}");
            }
        }
    }

    /// `pathweft.finished`: what finished since then, the oldest first.
    pub fn finished(&self, since: u64) -> Value {
        let s = self.finished.state();
        json!({ "finished": s.list.iter().filter(|f| f.time >= since).map(|f| json!({ "time": f.time, "name": f.name, "size": f.size, "dir": f.dir, "id": f.gid })).collect::<Vec<_>>() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn row(gid: &str, status: &str) -> Value {
        json!({ "gid": gid, "status": status, "totalLength": "5", "dir": "D:/Out", "files": [{ "path": "D:/Out/a.zip" }] })
    }

    #[test]
    fn a_finished_file_is_noted_once() {
        let mut s = State::default();
        assert!(finish(&row("a", "active"), 1).is_none() && finish(&row("a", "error"), 1).is_none());
        assert!(s.note(finish(&row("a", "complete"), 1).unwrap(), false) && !s.note(finish(&row("a", "complete"), 9).unwrap(), false));
        assert!(s.note(finish(&row("b", "complete"), 9).unwrap(), false), "the same file downloaded again");
        assert_eq!((s.list[0].time, s.list[0].name.as_str(), s.list[0].size, s.list.len()), (1, "a.zip", 5, 2));
        for n in 0..KEPT {
            s.note(finish(&row(&format!("n{n}"), "complete"), 10).unwrap(), false);
        }
        assert!(s.list.len() == KEPT && s.list[0].gid == "n0");
    }

    #[test]
    fn a_torrent_counts_when_it_has_its_files_and_its_metadata_never() {
        let torrent = |gid: &str, seeder: &str| json!({ "gid": gid, "status": "active", "seeder": seeder, "infoHash": "ab", "totalLength": "7", "dir": "D:/Out", "bittorrent": { "info": { "name": "Set" } }, "files": [{ "path": "D:/Out/Set/1.bin" }] });
        assert!(finish(&torrent("t", "false"), 1).is_none());
        let mut s = State::default();
        assert!(s.note(finish(&torrent("t", "true"), 1).unwrap(), true) && !s.note(finish(&torrent("later", "true"), 2).unwrap(), true));
        assert_eq!((s.list[0].name.as_str(), s.list[0].dir.as_path()), ("Set", Path::new("D:/Out")));
        let mut magnet = torrent("m", "false");
        (magnet["status"], magnet["followedBy"]) = (json!("complete"), json!(["t"]));
        assert!(finish(&magnet, 1).is_none());
    }
}
