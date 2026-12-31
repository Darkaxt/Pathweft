//! When each file finished (DL-39): kept here because the engine forgets it at its next start.

use super::mirrors::folder_and_name;
use crate::rpc_client::first_file;
use super::torrent_copies::Look;
use super::torrent_files::{FileId, TorrentFile};
use super::{Links, Store, now};
use crate::modules::write_json_atomic;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::collections::{HashMap, HashSet};
use std::path::{Path, PathBuf};
use std::sync::{Mutex, MutexGuard};
use std::time::UNIX_EPOCH;

const KEPT: usize = 1000;
pub(super) const FINISHED_KEYS: &[&str] = &[
    "gid", "status", "totalLength", "completedLength", "dir", "infoHash",
    "seeder", "bittorrent", "followedBy", "pathweftFiles", "pathweftListed", "writtenFile", "pathweftMark", "belongsTo",
];

#[derive(Debug, Clone, Serialize, Deserialize)]
struct Finish {
    /// Seconds since 1970.
    time: u64,
    name: String,
    size: u64,
    dir: PathBuf,
    gid: String,
    /// The file itself, of a torrent that has only this one and gave it another name or folder than `dir` and `name` say (#994).
    #[serde(default, skip_serializing_if = "no_path")]
    path: PathBuf,
    /// A torrent whose files are listed by themselves; it only says that it has finished.
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    by_file: bool,
    /// The place that was asked for, of a file that got another name because of one that was there (#980).
    #[serde(default, skip_serializing_if = "String::is_empty")]
    asked: String,
    /// When the file of a torrent was last written as it was told, in milliseconds since 1970: later than `time` when it was written
    /// again for a neighbour. 0 in the list of an earlier version.
    #[serde(default, skip_serializing_if = "is_zero")]
    written: u64,
}

fn no_path(p: &PathBuf) -> bool {
    p.as_os_str().is_empty()
}

fn is_zero(n: &u64) -> bool {
    *n == 0
}

fn written(place: &Path) -> Option<u64> {
    let at = std::fs::metadata(place).and_then(|m| m.modified()).ok()?;
    u64::try_from(at.duration_since(UNIX_EPOCH).ok()?.as_millis()).ok()
}

impl Finish {
    /// Where the file lies.
    fn place(&self) -> PathBuf {
        if no_path(&self.path) { self.dir.join(&self.name) } else { self.path.clone() }
    }

    /// What lies there is what was noted: nobody wrote to it since.
    fn is_still(&self, written: Option<u64>) -> bool {
        written.is_some_and(|at| at == self.written || at / 1000 <= self.time)
    }
}

#[derive(Default)]
struct State {
    list: Vec<Finish>,
    /// Complete files whose torrent goes on under another id, by the new id of the file: the old one.
    handed: HashMap<String, String>,
    /// The complete files of torrents that were looked at in this run, by download, each with its place: the list does not keep all of a
    /// long one.
    seen: HashMap<String, HashMap<usize, PathBuf>>,
    /// The engine's counts when its list was last read.
    counts: String,
    dirty: bool,
    loaded: bool,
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
    // A magnet's metadata or a .torrent file that became a download of its own, or that of a torrent in a link list.
    if d["followedBy"].as_array().is_some_and(|f| !f.is_empty()) || d["belongsTo"].is_string() {
        return None;
    }
    // A file whose bytes did not get to its own place is not there, whatever the torrent says.
    if d["pathweftFiles"]["selected"].as_array().is_some_and(|all| all.iter().any(|f| f["delivered"] == false)) {
        return None;
    }
    let (folder, file) = folder_and_name(d)?;
    let torrent_name = d["bittorrent"]["info"]["name"].as_str().filter(|n| !n.is_empty());
    if torrent && torrent_name.is_none() || file.starts_with("[METADATA]") {
        return None;
    }
    let place = folder.join(&file);
    let dir = if torrent { d["dir"].as_str().map(PathBuf::from).unwrap_or(folder) } else { folder };
    let name = torrent_name.map_or(file, str::to_string);
    let alone = torrent && d["pathweftFiles"]["count"] == 1;
    // By its parts: the engine writes both slashes.
    let path = if alone && place != dir.join(&name) { place } else { PathBuf::new() };
    let asked = if alone { first_file(d)["askedPath"].as_str().or(d["pathweftFiles"]["selected"][0]["askedPath"].as_str()).unwrap_or("").replace('/', "\\") } else { String::new() };
    Some(Finish {
        time,
        name,
        path,
        size: d["totalLength"].as_str().and_then(|n| n.parse().ok()).unwrap_or(0),
        dir,
        gid: d["gid"].as_str()?.into(),
        by_file: torrent && d["pathweftFiles"]["count"].as_u64().is_some_and(|n| n > 1),
        asked,
        written: 0,
    })
}

impl State {
    /// A torrent that goes on seeding after a restart has a new id but finished only once.
    fn note(&mut self, f: Finish, torrent: bool) -> bool {
        let known = self.list.iter().any(|k| k.gid == f.gid || torrent && k.name == f.name && k.dir == f.dir && k.path == f.path && k.size == f.size);
        if !known {
            self.dirty = true;
            self.list.push(f);
            let over = self.list.len().saturating_sub(KEPT);
            self.list.drain(..over);
        }
        !known
    }
}

impl Finished {
    pub fn open(dir: &Path) -> Self {
        let history = Self { file: dir.join("finished.json"), state: Mutex::default() };
        history.flush();
        history
    }

    fn load(&self) -> Result<Vec<Finish>, String> {
        match std::fs::read(&self.file) {
            Ok(raw) => serde_json::from_slice(&raw).or_else(|e| {
                // A damaged one is kept beside the new one; nothing could be noted any more otherwise.
                std::fs::rename(&self.file, self.file.with_extension("damaged.json")).map_err(|_| e.to_string())?;
                tracing::warn!("finished.json was damaged and is set aside");
                Ok(Vec::new())
            }),
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(Vec::new()),
            Err(e) => Err(e.to_string()),
        }
    }

    /// An error when the saved ones cannot be read: that is not the same as no (#486).
    pub(super) fn has(&self, gid: &str) -> Result<bool, String> {
        Ok(self.loaded()?.list.iter().any(|f| f.gid == gid))
    }

    /// Path, name and size of what finished under this id.
    pub(super) fn file(&self, gid: &str) -> Result<Option<(String, String, u64)>, String> {
        Ok(self.loaded()?.list.iter().find(|f| f.gid == gid).map(|f| (f.place().to_string_lossy().replace('/', "\\"), f.name.clone(), f.size)))
    }

    /// The place that was asked for, of a file that finished under another name.
    pub(super) fn asked(&self, id: &str) -> Option<String> {
        self.state().list.iter().find(|f| f.gid == id && !f.asked.is_empty()).map(|f| f.asked.clone())
    }

    /// Whether this file was complete at this place at the last look of this run.
    pub(super) fn has_seen(&self, gid: &str, f: &TorrentFile) -> bool {
        self.state().seen.get(gid).and_then(|files| files.get(&f.index)).is_some_and(|place| *place == f.place)
    }

    /// Only these are complete now. One that comes back was fetched anew (#997).
    pub(super) fn see_only(&self, gid: &str, files: &[&TorrentFile]) {
        if let Some(seen) = self.state().seen.get_mut(gid) {
            seen.retain(|n, _| files.iter().any(|f| f.index == *n));
        }
    }

    pub(super) fn forget_seen(&self, there: &HashSet<&str>) {
        self.state().seen.retain(|gid, _| there.contains(gid.as_str()));
    }

    /// The torrent `old` is added again as `new`. Its whole files stay finished, also when the engine writes them again: a piece that they
    /// share with a file that is chosen now is fetched once more, as an ended torrent keeps nothing of the others (#985).
    pub(super) fn hand_over(&self, old: &str, new: &str, files: &[TorrentFile]) {
        let mut state = self.state();
        for f in files.iter().filter(|f| f.state == "complete") {
            let id = |gid: &str| FileId { gid: gid.into(), index: f.index }.to_string();
            let (from, at) = (id(old), written(&f.place));
            if state.list.iter().any(|k| k.gid == from && k.is_still(at)) {
                state.handed.insert(id(new), from);
            }
        }
    }

    /// One complete file of the torrent `set`. The first look after a start brings no news. The engine tells a whole file at each start of its
    /// torrent, also under a new id: it is news when it was written after it was noted, unless it was handed over (#985).
    pub(super) fn note_file(&self, id: String, f: &TorrentFile, time: u64, set: &str, look: Look) {
        let (Some(dir), Some(name)) = (f.place.parent(), f.place.file_name().and_then(|n| n.to_str())) else { return };
        let gid = id.split('#').next().unwrap_or("").to_string();
        let news = look != Look::Start;
        let at = written(&f.place);
        let mut state = self.state();
        let handed = state.handed.remove(&id);
        state.seen.entry(gid.clone()).or_default().insert(f.index, f.place.clone());
        let asked = f.asked.as_ref().map(|p| p.to_string_lossy().into_owned()).unwrap_or_default();
        if let Some(n) = state.list.iter().position(|k| k.gid == id) {
            let k = &state.list[n];
            let moved = k.name != name || k.dir != dir;
            // Told once more it is no news. In another place, or written anew, it was let go and fetched again (#997).
            if !moved && (!news || at.is_none() || k.is_still(at)) {
                return;
            }
            let time = if news { time } else { k.time };
            state.list.remove(n);
            state.dirty = true;
            let to = state.list.iter().rposition(|k| k.time <= time).map_or(0, |n| n + 1);
            state.list.insert(to, Finish { time, name: name.into(), size: f.length, dir: dir.into(), gid: id, path: PathBuf::new(), by_file: false, asked, written: at.unwrap_or(0) });
            return;
        }
        let known = |k: &Finish| !news || k.is_still(at) || handed.as_ref() == Some(&k.gid);
        // An earlier version listed the torrent as a whole.
        if state.list.iter().any(|k| !k.by_file && (k.gid == gid || k.name == set && !set.is_empty() && dir.starts_with(&k.dir)) && known(k)) {
            return;
        }
        // Programs find it by the id that it has now.
        if news && let Some(k) = state.list.iter_mut().find(|k| k.gid.contains('#') && k.name == name && k.dir == dir && k.size == f.length && known(k)) {
            (k.gid, k.asked, k.written) = (id, asked, at.unwrap_or(0));
            state.dirty = true;
            return;
        }
        state.note(Finish { time, name: name.into(), size: f.length, dir: dir.into(), gid: id, path: PathBuf::new(), by_file: false, asked, written: at.unwrap_or(0) }, !news);
    }

    pub(super) fn flush(&self) {
        if let Err(e) = self.try_flush() {
            tracing::warn!("Finish history: {e}");
        }
    }

    fn loaded(&self) -> Result<MutexGuard<'_, State>, String> {
        let mut state = self.state();
        if !state.loaded {
            let list = self.load()?;
            let pending = std::mem::replace(&mut state.list, list);
            for f in pending {
                state.note(f, false);
            }
            state.loaded = true;
        }
        Ok(state)
    }

    fn try_flush(&self) -> Result<(), String> {
        let mut state = self.loaded()?;
        if state.dirty {
            write_json_atomic(&self.file, &state.list)?;
            state.dirty = false;
        }
        Ok(())
    }

    fn state(&self) -> MutexGuard<'_, State> {
        self.state.lock().unwrap_or_else(|e| e.into_inner())
    }
}

/// The ids in the saved history, read before the engine starts. A damaged one is set aside once the service opens it.
pub(super) fn saved_ids(downloads_dir: &Path) -> Result<HashSet<String>, String> {
    let raw = super::session_file::read_once(&downloads_dir.join("finished.json"))?.unwrap_or_default();
    Ok(serde_json::from_slice::<Vec<Finish>>(&raw).unwrap_or_default().into_iter().map(|f| f.gid).collect())
}

fn rejects_finish(store: &Store, gid: &str, size: u64) -> bool {
    store.replaced.contains(gid) || store.adding().any(|g| g == gid) || store.downloads.get(gid).is_some_and(|h| h.not_the_file(size)) || store.page_in_move(gid, size)
}

impl Links {
    /// Notes a finish at once. False when it could not be saved.
    pub(super) fn keep_finish(&self, d: &Value) -> bool {
        if let Some(f) = finish(d, now()) {
            self.finished.state().note(f, d.get("infoHash").is_some());
        }
        self.finished.try_flush().map_err(|e| tracing::warn!("Finish history: {e}")).is_ok()
    }

    pub(super) async fn follow_finished(&self) {
        self.finished.flush();
        let Ok(stat) = self.rpc.get_global_stat().await else { return };
        let count = |n: &str| stat[n].as_str().unwrap_or("").to_string();
        let counts = ["numActive", "numWaiting", "numStopped", "numStoppedTotal"].map(count).join(":");
        let mut rows = Vec::new();
        if self.finished.state().counts != counts {
            let Ok(stopped) = self.rpc.tell_stopped_all_keys(FINISHED_KEYS).await else { return };
            rows = stopped;
            self.finished.state().counts = counts;
            for d in rows.iter().filter(|d| d["followedBy"].is_array()) {
                if !self.led_his(d).await {
                    self.finished.state().counts.clear();
                }
            }
            self.drop_parts().await;
        }
        // A torrent changes no count when it goes from downloading to seeding.
        if count("numActive") != "0" {
            rows.extend(self.rpc.tell_active_keys(FINISHED_KEYS).await.unwrap_or_default());
        }
        for d in rows.iter().filter(|d| !d["followedBy"].is_array()) {
            // Not written down it is at the next look at that torrent.
            let _ = self.keep_listed(d);
            if d["infoHash"].is_string() {
                self.files_complete(d, Look::Round);
            }
        }
        let at = now();
        let mut new = false;
        for d in &rows {
            let Some(f) = finish(d, at) else { continue };
            // A page that came in place of the file is taken away again.
            let (rejected, pending) = {
                let store = self.store();
                (rejects_finish(&store, &f.gid, f.size), !store.replaced.contains(&f.gid))
            };
            if rejected {
                if pending { self.finished.state().counts.clear(); }
                continue;
            }
            new |= self.finished.state().note(f, d.get("infoHash").is_some());
        }
        if new {
            self.finished.flush();
        }
    }

    /// `pathweft.finished`: what finished since then, the oldest first.
    pub fn finished(&self, since: u64) -> Value {
        let s = self.finished.state();
        json!({ "finished": s.list.iter().filter(|f| f.time >= since && !f.by_file).map(|f| json!({ "time": f.time, "name": f.name, "size": f.size, "dir": if no_path(&f.path) { &f.dir } else { f.path.parent().unwrap_or(&f.dir) }, "path": f.place(), "id": f.gid })).collect::<Vec<_>>() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn row(gid: &str, status: &str) -> Value {
        json!({ "gid": gid, "status": status, "totalLength": "5", "dir": "D:/Out", "files": [{ "path": "D:/Out/a.zip" }] })
    }

    #[test]
    fn an_exhausted_short_page_becomes_a_failure_and_cannot_enter_history() {
        use super::super::{Handed, Step, replacement::{Next, job_for}};
        let handed: Handed = serde_json::from_value(json!({
            "source": { "kind": "direct", "url": "https://b.example/file" }, "size": 100,
            "mirrors": { "at": 1, "list": [
                { "source": { "kind": "direct", "url": "https://a.example/file" }, "ended": true, "said": "A: gone" },
                { "source": { "kind": "direct", "url": "https://b.example/file" }, "ended": true, "said": "B: returned a page" }
            ] }
        })).unwrap();
        let mut store = Store::default();
        store.downloads.insert("b".into(), handed);
        assert!(rejects_finish(&store, "b", 5));
        store.moving.insert("b".into(), super::super::Moving { to: "c".into(), since: 1, row: None });
        assert!(rejects_finish(&store, "c", 5) && !rejects_finish(&store, "c", 100));
        store.moving.clear();
        store.replace_handed("b", |h| job_for("job-b".into(), h, 0, Path::new("out"), "file.zip", Default::default(), Next::BadPage(None))).unwrap();
        assert_eq!(store.jobs[0].step, Step::Failed);
        assert_eq!(store.jobs[0].note, "A: gone; B: returned a page");
        assert_eq!(store.jobs[0].options["allow-overwrite"], "false");
        assert!(rejects_finish(&store, "b", 5));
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
    fn an_unsaved_finish_is_retried_without_another_finish() {
        let dir = std::env::temp_dir().join(format!("pathweft-finish-{}", rand::random::<u64>()));
        let history = Finished::open(&dir);
        history.state().note(finish(&row("a", "complete"), 1).unwrap(), false);
        assert!(history.try_flush().is_err());
        std::fs::create_dir(&dir).unwrap();
        history.try_flush().unwrap();
        let reopened = Finished::open(&dir);
        assert_eq!(reopened.state().list.iter().map(|f| f.gid.as_str()).collect::<Vec<_>>(), ["a"]);
        std::fs::remove_dir_all(&dir).unwrap();
    }

    #[test]
    fn a_damaged_history_is_set_aside() {
        let dir = std::env::temp_dir().join(format!("pathweft-finish-{}", rand::random::<u64>()));
        std::fs::create_dir(&dir).unwrap();
        std::fs::write(dir.join("finished.json"), "[{").unwrap();
        let history = Finished::open(&dir);
        history.state().note(finish(&row("a", "complete"), 1).unwrap(), false);
        history.try_flush().unwrap();
        assert!(Finished::open(&dir).has("a") == Ok(true) && dir.join("finished.damaged.json").exists());
        std::fs::remove_dir_all(&dir).unwrap();
    }

    #[test]
    fn a_history_that_cannot_be_read_does_not_say_no() {
        use std::os::windows::fs::OpenOptionsExt;
        let dir = std::env::temp_dir().join(format!("pathweft-finish-{}", rand::random::<u64>()));
        std::fs::create_dir(&dir).unwrap();
        let first = Finished::open(&dir);
        first.state().note(finish(&row("a", "complete"), 1).unwrap(), false);
        first.try_flush().unwrap();
        let held = std::fs::OpenOptions::new().read(true).share_mode(0).open(dir.join("finished.json")).unwrap();
        let history = Finished::open(&dir);
        assert!(history.has("a").is_err() && saved_ids(&dir).is_err());
        drop(held);
        assert!(history.has("a") == Ok(true) && history.has("b") == Ok(false));
        assert_eq!(saved_ids(&dir).unwrap(), HashSet::from(["a".to_string()]));
        std::fs::remove_dir_all(&dir).unwrap();
    }

    #[test]
    fn a_torrent_that_an_older_version_noted_is_not_noted_again_file_by_file() {
        let dir = std::env::temp_dir().join(format!("pathweft-finish-{}", rand::random::<u64>()));
        let old: Finish = serde_json::from_value(json!({ "time": 1, "name": "Set", "size": 7, "dir": "D:/Out", "gid": "t" })).unwrap();
        let history = Finished::open(&dir);
        history.state().note(old, true);
        let file = TorrentFile { index: 1, place: "D:/Out/Set/1.bin".into(), length: 7, ..Default::default() };
        // Its state was read after the update, also under a new id.
        for id in ["t#1", "u#1"] {
            history.note_file(id.into(), &file, 2, "Set", Look::Start);
        }
        assert_eq!(history.state().list.len(), 1);
        // An event is news, but only once.
        for _ in 0..2 {
            history.note_file("u#1".into(), &file, 2, "Set", Look::File(1));
        }
        assert_eq!(history.state().list.iter().map(|f| f.gid.as_str()).collect::<Vec<_>>(), ["t", "u#1"]);
    }

    /// #997: the torrent and the number of the file stay the same.
    #[test]
    fn a_file_that_is_fetched_again_under_its_id_is_a_new_finish() {
        let dir = std::env::temp_dir().join(format!("pathweft-finish-{}", rand::random::<u64>()));
        std::fs::create_dir_all(dir.join("b")).unwrap();
        let history = Finished::open(&dir);
        let file = |place: &Path, asked: Option<PathBuf>| TorrentFile { index: 1, place: place.into(), length: 5, state: "complete", asked, ..Default::default() };
        let put = |place: &Path, secs: u64| {
            std::fs::write(place, "whole").unwrap();
            std::fs::File::options().write(true).open(place).unwrap().set_modified(UNIX_EPOCH + std::time::Duration::from_secs(secs)).unwrap();
        };
        let entry = || { let s = history.state(); assert_eq!(s.list.len(), 1); (s.list[0].dir.join(&s.list[0].name), s.list[0].time) };
        let (a, b) = (dir.join("1.bin"), dir.join("b").join("1.1.bin"));
        put(&a, 100);
        for time in [100, 150] {
            history.note_file("t#1".into(), &file(&a, None), time, "Set", Look::File(1));
            assert_eq!(entry(), (a.clone(), 100), "told once more it is the same");
        }
        put(&b, 200);
        history.note_file("t#1".into(), &file(&b, Some(dir.join("b").join("1.bin"))), 200, "Set", Look::File(1));
        assert_eq!((entry(), history.asked("t#1")), ((b.clone(), 200), Some(dir.join("b").join("1.bin").to_string_lossy().into_owned())));
        // Written anew at its place.
        put(&b, 300);
        history.note_file("t#1".into(), &file(&b, None), 300, "Set", Look::Start);
        assert_eq!(entry(), (b.clone(), 200), "the first look brings no news");
        history.note_file("t#1".into(), &file(&b, None), 300, "Set", Look::File(1));
        assert_eq!(entry(), (b, 300));
        std::fs::remove_dir_all(&dir).unwrap();
    }

    /// #985: only the hand-over tells a file that the engine wrote again for its neighbour from one that was fetched anew.
    #[test]
    fn a_file_that_is_handed_over_stays_finished_until_somebody_changes_it() {
        let dir = std::env::temp_dir().join(format!("pathweft-finish-{}", rand::random::<u64>()));
        std::fs::create_dir(&dir).unwrap();
        let place = dir.join("1.bin");
        std::fs::write(&place, "whole").unwrap();
        let written_at = |secs: u64| std::fs::File::options().write(true).open(&place).unwrap().set_modified(UNIX_EPOCH + std::time::Duration::from_secs(secs)).unwrap();
        let history = Finished::open(&dir);
        let file = TorrentFile { index: 1, place: place.clone(), length: 5, state: "complete", ..Default::default() };
        let told = |gid: &str, time| history.note_file(format!("{gid}#1"), &file, time, "Set", Look::File(1));
        let ids = || history.state().list.iter().map(|f| (f.gid.clone(), f.time)).collect::<Vec<_>>();
        written_at(100);
        told("a", 100);
        // Twice: the second time it is already later than its entry.
        for (old, new, at) in [("a", "b", 200), ("b", "c", 300)] {
            history.hand_over(old, new, std::slice::from_ref(&file));
            written_at(at);
            told(new, at);
            assert_eq!(ids(), [(format!("{new}#1"), 100)]);
        }
        // Changed or gone before the hand-over, it is fetched for its own sake.
        written_at(400);
        history.hand_over("c", "d", std::slice::from_ref(&file));
        written_at(500);
        told("d", 500);
        std::fs::remove_file(&place).unwrap();
        history.hand_over("d", "e", std::slice::from_ref(&file));
        std::fs::write(&place, "whole").unwrap();
        written_at(600);
        told("e", 600);
        assert_eq!(ids(), [("c#1".into(), 100), ("d#1".into(), 500), ("e#1".into(), 600)]);
        std::fs::remove_dir_all(&dir).unwrap();
    }

    /// #994: another file has the name of the torrent, or it was given its own.
    #[test]
    fn the_only_file_of_a_torrent_is_told_where_it_lies() {
        let dir = std::env::temp_dir().join(format!("pathweft-finish-{}", rand::random::<u64>()));
        std::fs::create_dir(&dir).unwrap();
        let row = |gid: &str, path: &str, asked: &str| {
            let mut file = json!({ "index": "1", "path": path });
            if !asked.is_empty() {
                file["askedPath"] = json!(asked);
            }
            json!({ "gid": gid, "status": "complete", "infoHash": "ab", "totalLength": "5", "dir": "D:/Out", "bittorrent": { "info": { "name": "a.iso" } }, "pathweftFiles": { "count": 1, "first": { "path": path }, "selected": [file] } })
        };
        let history = Finished::open(&dir);
        let note = |d: &Value| history.state().note(finish(d, 1).unwrap(), true);
        assert!(note(&row("plain", "D:/Out/a.iso", "")) && note(&row("number", "D:/Out/a.1.iso", "D:/Out/a.iso")) && note(&row("own", "D:/Out/b/mine.iso", "")));
        assert!(!note(&row("later", "D:/Out/a.1.iso", "")), "it goes on seeding under another id");
        history.flush();
        let history = Finished::open(&dir);
        let file = |gid: &str| history.file(gid).unwrap().unwrap();
        assert_eq!(file("plain").0, "D:\\Out\\a.iso");
        assert_eq!((file("number").0.as_str(), file("number").1.as_str()), ("D:\\Out\\a.1.iso", "a.iso"));
        assert_eq!((history.asked("number").as_deref(), history.asked("plain")), (Some("D:\\Out\\a.iso"), None));
        assert_eq!(file("own").0, "D:\\Out\\b\\mine.iso");
        std::fs::remove_dir_all(&dir).unwrap();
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
