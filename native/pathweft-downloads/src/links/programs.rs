//! Downloads that other programs submit (docs/DOWNLOADS-PROGRAMS.md): which files belong to which submission, kept in programs.json.
//! A file is recorded as uncertain before it is added and gets its id afterwards, so a crash in between never adds it twice
//! (PROG-03, PROG-06). Its id changes when its link is renewed; every part that adds a download again says so through `moved`.

use super::{Links, Plan, Source, Step, Store, now};
use crate::modules::write_json_atomic;
use crate::resolver::{Found, Kind, LinkFile};
use crate::rpc_client::CallError;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::collections::{HashMap, HashSet};
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, MutexGuard};
use std::time::{Duration, Instant};

mod choices;
mod files;
mod full;
mod joined;
mod lists;
mod routes;
#[cfg(test)] mod shared_tests;
#[cfg(test)] mod tests;
#[cfg(test)] mod torbox_tests;
mod touch;
mod waiting;
use super::torrent_files::{FileId, Want};
use files::{file_id, gid_of, index_of};
pub use full::{Go, Routes, Take, gone, shown_name};
pub(super) use joined::{with_files, without_files};
pub(super) use routes::Stands;
pub use waiting::waiting_for_choice;
pub(super) use waiting::described as is_described;

const KEPT: usize = 1000;
/// How long a file must be in no list before it counts as finished or removed: the engine moves one between its lists
/// while it is paused or renewed, and several looks fall into that moment.
const GONE_AFTER: Duration = Duration::from_secs(5);
pub const MAX_FILES: usize = 256;
const CUT_OFF: &str = "Pathweft was interrupted while adding this file; look at the list of downloads before submitting it again";

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
enum State {
    Open,
    /// The engine gave up; the user or the program may try it again.
    Failed,
    Complete,
    Cancelled,
    Uncertain,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
struct Item {
    url: String,
    name: String,
    #[serde(default)]
    size: u64,
    #[serde(default)]
    done: u64,
    /// The engine's id or a waiting job's; empty when it was never added. A file of a torrent in the engine has `<gid>#<its number there>`.
    #[serde(default)]
    id: String,
    #[serde(default)]
    path: String,
    state: State,
    #[serde(default)]
    error: String,
    /// The link of the submission it came from, and its number inside that torrent or link list, 0 for a link that is one file.
    #[serde(default, skip_serializing_if = "none")]
    part: usize,
    #[serde(default, skip_serializing_if = "none")]
    file: usize,
    /// Its number in the submission, 0 while that is its place in the list.
    #[serde(default, skip_serializing_if = "none")]
    number: usize,
    /// Where a file of a link list goes: a torrent in it numbers its files in its own way.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    place: String,
    /// A file of a torrent that is a download of its own, as TorBox gives them.
    #[serde(default, skip_serializing_if = "no")]
    alone: bool,
    /// The owner has this download too.
    #[serde(default, skip_serializing_if = "no")]
    shared: bool,
    /// Its path inside the torrent, as `find` gives it, whatever its name on the disk is (TORR-13).
    #[serde(default, skip_serializing_if = "String::is_empty")]
    inside: String,
    /// Whether it comes from TorBox; None while no route is settled (TORR-13).
    #[serde(default, skip_serializing_if = "Option::is_none")]
    torbox: Option<bool>,
    /// Where this submission wants a file of a download that it joined; empty: where the download has it.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    at: String,
    /// This submission paused it; the file goes on while another one wants it.
    #[serde(default, skip_serializing_if = "no")]
    paused: bool,
    #[serde(skip)]
    paused_at: Option<Instant>,
    /// Since when it is in no list.
    #[serde(skip)]
    missing: Option<Instant>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
struct Submission {
    id: String,
    /// The allowed program's id; empty for one that asked without a key.
    #[serde(default)]
    program: String,
    name: String,
    key: String,
    fingerprint: String,
    folder: PathBuf,
    created: u64,
    items: Vec<Item>,
    /// The links that were taken, of a full submission.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    parts: Vec<lists::Part>,
}

fn none(n: &usize) -> bool {
    *n == 0
}

fn no(b: &bool) -> bool {
    !*b
}

#[derive(Default, Serialize, Deserialize)]
struct Book {
    #[serde(default)]
    submissions: Vec<Submission>,
    /// Files that were chosen, until the engine has the choice in its session.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    choices: Vec<choices::Choice>,
    /// The submission being added this moment, and the ids that changed meanwhile.
    #[serde(skip)]
    adding: Option<String>,
    #[serde(skip)] moves: Vec<(String, String)>,
    #[serde(skip)] pending_parted: Vec<super::Parted>,
    /// The files of torrents that wait for a choice, as they were read last.
    #[serde(skip)]
    shown: waiting::Shown,
}

/// Who submits what (PROG-03).
#[derive(Debug, Clone, Default)]
pub struct Order {
    pub program: String,
    pub name: String,
    pub key: String,
    pub fingerprint: String,
    pub folder: PathBuf,
}

/// What a file does now, beside what is written down.
#[derive(Debug, Clone, Default)]
struct Live {
    state: &'static str,
    speed: u64,
    note: String,
    /// When a waiting file is tried again by itself (Unix seconds), 0 when that is not set.
    retry_at: u64,
    phase: Option<&'static str>,
    /// It comes from TorBox; None where that is not told, as in the finish history.
    torbox: Option<bool>,
    /// Its address was fetched with the user's account (#718).
    with_account: bool,
    /// Of a file inside a torrent: high, normal or low.
    priority: String,
    /// The engine does not hold this download of a link list for a choice.
    free: bool,
    metadata_paused: bool,
}

pub struct Programs {
    file: PathBuf,
    book: Mutex<Book>,
    /// One submission at a time: two with the same key must not both find nothing.
    pub(super) one: tokio::sync::Mutex<()>,
    /// A chosen download is let go, or a pause takes that back: never both at once.
    go: tokio::sync::Mutex<()>,
}

/// A file that is gone cannot be compared any more: its request ends in `?` and is known by its path and choices.
fn same_request(kept: &str, asked: &str) -> bool {
    kept == asked || asked.strip_suffix('?').is_some_and(|b| !b.is_empty() && kept.starts_with(b))
}

fn refused(reason: &str, message: &str) -> Value {
    json!({ "refused": reason, "message": message })
}

impl Item {
    /// One that is about to be added.
    fn of(f: &Found) -> Self {
        Self {
            url: crate::mega::link::shown(&crate::resolver::text::without_sign_in(&f.url)).into_owned(),
            name: f.name.clone().unwrap_or_default(),
            size: f.size.unwrap_or(0),
            done: 0,
            id: String::new(),
            path: String::new(),
            state: State::Uncertain,
            error: CUT_OFF.into(),
            part: 0,
            file: 0,
            number: 0,
            place: String::new(),
            alone: false,
            shared: false,
            inside: String::new(),
            torbox: None,
            at: String::new(),
            paused: false,
            paused_at: None,
            missing: None,
        }
    }
}

impl Book {
    /// The submission this order was given for before: Err when its key stands for other links.
    fn known(&self, o: &Order) -> Result<Option<&Submission>, ()> {
        let mine = |s: &&Submission| {
            s.key == o.key && (!o.program.is_empty() && s.program == o.program || s.name == o.name && (o.program.is_empty() || s.program.is_empty()))
        };
        match self.submissions.iter().rev().find(mine) {
            Some(s) if same_request(&s.fingerprint, &o.fingerprint) => Ok(Some(s)),
            Some(_) => Err(()),
            None => Ok(None),
        }
    }

    fn follow(&mut self, old: &str, new: &str) {
        for i in self.submissions.iter_mut().flat_map(|s| s.items.iter_mut()).filter(|i| gid_of(&i.id) == old && matches!(i.state, State::Open | State::Failed | State::Complete)) {
            if let Some(n) = index_of(&i.id) {
                i.id = file_id(new, n);
            }
            if i.state == State::Complete {
                continue;
            }
            if index_of(&i.id).is_none() {
                i.id = new.into();
            }
            i.state = State::Open;
            i.error.clear();
            i.missing = None;
        }
        self.follow_choices(old, new);
        self.keep_owner(new);
        if self.adding.is_some() {
            self.moves.push((old.to_string(), new.to_string()));
        }
    }

    fn begin(&mut self, o: Order, links: &[Found]) -> String {
        self.begin_with(o, links.iter().map(Item::of).collect(), Vec::new())
    }

    fn begin_with(&mut self, o: Order, mut items: Vec<Item>, parts: Vec<lists::Part>) -> String {
        // Contract 8: a program is shown these again, also in the older form.
        for i in items.iter_mut().filter(|_| !parts.is_empty()) {
            i.url = crate::resolver::text::public_address(&i.url);
        }
        let id = format!("sub-{}", hex::encode(rand::random::<[u8; 16]>()));
        // Old ones make room, never one with a file that is still to come.
        while self.submissions.len() >= KEPT {
            let Some(at) = self.submissions.iter().position(|s| s.items.iter().all(|i| i.state != State::Open)) else { break };
            self.submissions.remove(at);
        }
        self.submissions.push(Submission { id: id.clone(), program: o.program, name: o.name, key: o.key, fingerprint: o.fingerprint, folder: o.folder, created: now(), items, parts });
        self.adding = Some(id.clone());
        self.moves.clear();
        self.pending_parted.clear();
        id
    }

    /// These files joined a download the owner has.
    fn joined(&mut self, id: &str, files: &[usize]) {
        for i in self.submissions.iter_mut().filter(|s| s.id == id).flat_map(|s| s.items.iter_mut()).enumerate().filter(|(n, _)| files.contains(n)).map(|(_, i)| i) {
            i.shared = true;
        }
    }

    /// Whoever joins a download that the owner has shares it with him, also when the submission that joined first has let go of it.
    fn keep_owner(&mut self, id: &str) {
        let id = gid_of(id);
        if self.submissions.iter().flat_map(|s| &s.items).any(|i| gid_of(&i.id) == id && i.shared) {
            self.share(id);
        }
    }

    fn added(&mut self, id: &str, ids: &[(usize, String)], errors: &[(usize, String, bool)]) {
        let (moves, parted) = (std::mem::take(&mut self.moves), std::mem::take(&mut self.pending_parted));
        self.adding = None;
        let Some(s) = self.submissions.iter_mut().find(|s| s.id == id) else { return };
        let mut now = HashSet::new();
        for (n, first) in ids {
            let Some(i) = s.items.get_mut(*n) else { continue };
            i.id = moves.iter().fold(first.clone(), |at, (old, new)| if *old == at { new.clone() } else { at });
            i.state = State::Open;
            i.error.clear();
            now.insert(i.id.clone());
        }
        for (n, message, uncertain) in errors {
            let Some(i) = s.items.get_mut(*n) else { continue };
            i.state = if *uncertain { State::Uncertain } else { State::Failed };
            i.error = message.clone();
        }
        self.replay_parted(id, &parted, &moves, &mut now);
        self.number_files();
        for id in now {
            self.keep_owner(&id);
        }
    }

    /// Takes over what the lists say about the files that were asked for; tells what each does now, and whether something
    /// changed that must be written down.
    /// `seen`: by the download, or by the file itself where only that is known.
    fn look(&mut self, asked: &HashSet<String>, seen: &HashMap<String, Seen>, at: Instant) -> (HashMap<String, Live>, bool) {
        let (mut lives, mut changed) = (HashMap::new(), false);
        let running = self.run_by_somebody();
        let rows = self.submissions.iter_mut().flat_map(|Submission { parts, items, .. }| {
            let parts: &Vec<lists::Part> = parts;
            items.iter_mut().filter(move |i| !parts.get(i.part).is_some_and(|p| p.selection_failed && i.file == 0))
                .map(move |i| (parts.get(i.part).filter(|p| p.choose), i))
        });
        for (choosing, i) in rows {
            let unchosen = i.file == 0 && choosing.is_some_and(|p| !p.names);
            // One that was renewed since the lists were read has another id now.
            if !matches!(i.state, State::Open | State::Failed) || !asked.contains(&i.id) {
                continue;
            }
            let Some(has) = seen.get(&i.id).or_else(|| seen.get(gid_of(&i.id)).filter(|has| i.is_in(has))) else {
                if at.duration_since(*i.missing.get_or_insert(at)) < GONE_AFTER {
                    continue;
                }
                // The engine sets the space of a torrent's files aside at once: there the size alone says nothing.
                if i.size > 0 && !unchosen && (i.file == 0 || i.alone || i.done >= i.size) && i.at.is_empty() && whole(&i.path, i.size) {
                    (i.state, i.done) = (State::Complete, i.size);
                    i.error.clear();
                    changed = true;
                } else if i.state == State::Open {
                    i.state = State::Cancelled;
                    i.error = "It was removed from the list in Pathweft".into();
                    changed = true;
                }
                continue;
            };
            i.missing = None;
            // The finish history does not tell the way; a row in the lists that did not come from a source is the engine's own.
            let torbox = has.live.torbox.or(i.torbox).or(has.read.is_some().then_some(false));
            if i.torbox != torbox {
                (i.torbox, changed) = (torbox, true);
            }
            // It waits to choose from a download of others, whose files are not its own.
            if i.file == 0 && !i.alone && choosing.is_some_and(|p| p.joined) && !matches!(has.live.state, "cancelled" | "failed") {
                lives.insert(i.id.clone(), Live { speed: 0, ..has.live.clone() });
                continue;
            }
            // Nor is one of TorBox its own before it is chosen, whoever has it fetched.
            if i.alone && choosing.is_some() && !matches!(has.live.state, "cancelled" | "failed") {
                lives.entry(i.id.clone()).or_insert_with(|| Live { speed: 0, ..has.live.clone() });
                continue;
            }
            // A torrent in a link list numbers its files in its own way.
            if !i.place.is_empty() && choosing.is_none() && has.described && index_of(&i.id).is_none() && !has.torrent_name.is_empty()
                && let Some(n) = has.files.iter().find(|f| f.index > 0 && f.lies_at(&i.place)).map(|f| f.index)
            {
                (i.id, changed) = (file_id(&i.id, n), true);
            }
            let (is, whole) = i.seen_as(has);
            i.done = is.done;
            let (mut live, own_error) = i.live_as(has, whole);
            if index_of(&i.id).is_some() {
                live.priority = i.own(has).map(|f| f.priority.clone()).unwrap_or_default();
            }
            // Paused here only, it runs again because somebody else, the owner in the window, let it go on. One that he wants too runs for him.
            let his = if i.alone { i.shared } else { i.own(has).is_some_and(|f| f.own) };
            if i.paused && !his && !running.contains(&i.id) && ["downloading", "waiting"].contains(&has.live.state) && i.runs_in(has) && i.paused_at.is_none_or(|p| has.read.is_some_and(|r| p < r)) {
                (i.paused, changed) = (false, true);
            }
            let state = match live.state {
                "complete" => State::Complete,
                // Another file of the same torrent may still be on its way.
                _ if whole => State::Complete,
                "cancelled" => State::Cancelled,
                "failed" => State::Failed,
                _ => State::Open,
            };
            let name = if is.name.is_empty() { &i.name } else { &is.name };
            let size = if is.size > 0 { is.size } else { i.size };
            let error = if state == State::Complete { "" } else { own_error.as_str() };
            if (state, &is.path, name, size, error) != (i.state, &i.path, &i.name, i.size, i.error.as_str()) {
                (i.state, i.name, i.path, i.size, i.error) = (state, name.clone(), is.path, size, error.to_string());
                changed = true;
            }
            lives.insert(i.id.clone(), live);
        }
        (lives, changed)
    }

    fn open_ids(&self, only: Option<&str>, failed_too: bool) -> HashSet<String> {
        self.submissions.iter().filter(|s| only.is_none_or(|o| s.id == o)).flat_map(|s| s.items.iter())
            .filter(|i| !i.id.is_empty() && (i.state == State::Open || failed_too && i.state == State::Failed)).map(|i| i.id.clone()).collect()
    }

    fn told(&self, id: &str, lives: &HashMap<String, Live>) -> Value {
        match self.submissions.iter().find(|s| s.id == id) {
            Some(s) => json!({ "submission": self.view(s, lives) }),
            None => refused("unknown_submission", "Pathweft has no such submission."),
        }
    }
}

fn text(s: &str) -> Option<&str> {
    (!s.is_empty()).then_some(s)
}

/// The engine forgets what it finished when it restarts: the file itself tells.
fn whole(path: &str, size: u64) -> bool {
    !path.is_empty() && std::fs::metadata(path).is_ok_and(|m| m.is_file() && m.len() == size) && !Path::new(&format!("{path}.aria2")).exists()
}

/// One download as the engine's list or the waiting list has it.
#[derive(Debug, Clone, Default)]
struct Seen {
    live: Live,
    name: String,
    path: String,
    /// As in `Inside`, of one that the finish history tells.
    asked: String,
    dir: String,
    torrent_name: String,
    file_count: usize,
    size: u64,
    done: u64,
    error: String,
    /// Of a download that carries a submission's mark: its files, and how many of them a link list has.
    files: Vec<full::Inside>,
    holds: usize,
    /// The engine has the torrent's description, so `files` are its chosen ones.
    described: bool,
    /// Its files that submissions want at other places, by their numbers, and what became of that.
    placed: Vec<(usize, super::Placed)>,
    /// When the list was asked for.
    read: Option<Instant>,
}

fn from_engine(d: &Value) -> Seen {
    let number = |name: &str| d[name].as_str().and_then(|s| s.parse().ok()).unwrap_or(0);
    let path = crate::rpc_client::first_file(d)["path"].as_str().unwrap_or("").replace('/', "\\");
    let dir = d["dir"].as_str().unwrap_or("").replace('/', "\\");
    let torrent_name = d["bittorrent"]["info"]["name"].as_str().unwrap_or("").replace('/', "\\");
    let file_count = d["pathweftFiles"]["count"]
        .as_u64()
        .map(|n| n as usize)
        .unwrap_or_else(|| d["files"].as_array().map_or(0, Vec::len));
    let state = match d["status"].as_str().unwrap_or("") {
        "active" => "downloading",
        "paused" => "paused",
        "complete" => "complete",
        "error" => "failed",
        "removed" => "cancelled",
        _ => "waiting",
    };
    let error = if state == "failed" { d["errorMessage"].as_str().filter(|e| !e.is_empty()).unwrap_or("The download failed").to_string() } else { String::new() };
    let name = Path::new(&path).file_name().and_then(|n| n.to_str()).unwrap_or("").to_string();
    Seen { live: Live { state, metadata_paused: state == "paused" && !is_described(d), speed: number("downloadSpeed"), free: lists::holds(d) > 0 && d["pathweftChoose"] != "true", ..Default::default() }, name, path, dir, torrent_name, file_count, size: number("totalLength"), done: number("completedLength"), error, files: full::inside(d), holds: lists::holds(d), described: d["bittorrent"].is_object() && d["pathweftChoose"] != "true", ..Default::default() }
}

impl Programs {
    /// An error when the list is there but cannot be read: it must not be taken for an empty one and saved over.
    pub fn open(dir: &Path) -> Result<Arc<Self>, String> {
        let file = dir.join("programs.json");
        let mut book = match super::session_file::read_there(&file)? {
            Some(raw) => serde_json::from_slice(&raw).unwrap_or_else(|_| {
                let _ = std::fs::rename(&file, file.with_extension("damaged.json"));
                tracing::warn!("programs.json was damaged and is set aside");
                Book::default()
            }),
            None => Book::default(),
        };
        // The engine tries failed ones of its session again when it starts.
        for s in &mut book.submissions {
            for i in s.items.iter_mut().filter(|i| i.state == State::Failed && !i.id.is_empty()) {
                if !s.parts.get(i.part).is_some_and(|p| p.selection_failed) {
                    i.state = State::Open;
                }
            }
        }
        let shorter = book.shorten() | book.number_files();
        let programs = Self { file, book: Mutex::new(book), one: tokio::sync::Mutex::default(), go: tokio::sync::Mutex::default() };
        if shorter {
            let _ = programs.save();
        }
        Ok(Arc::new(programs))
    }

    fn book(&self) -> MutexGuard<'_, Book> {
        self.book.lock().unwrap_or_else(|e| e.into_inner())
    }

    fn save(&self) -> Result<(), String> {
        let r = write_json_atomic(&self.file, &*self.book());
        if let Err(e) = &r {
            tracing::warn!("{e}");
        }
        r
    }

    fn has_file(&self, id: &str) -> bool {
        self.open_ids(None, true).iter().any(|i| gid_of(i) == id)
    }

    fn open_ids(&self, only: Option<&str>, failed_too: bool) -> HashSet<String> {
        self.book().open_ids(only, failed_too)
    }
}

impl Links {
    /// The one way a download gets another id (#489, #491): `change` and the note for its program are written down together, and only then
    /// does the programs' list follow; the note goes once that is saved too. An error, with nothing changed, when it could not be written.
    pub(super) fn change_id(&self, s: &mut Store, old: &str, new: &str, change: impl FnOnce(&mut Store) -> Result<(), String>) -> Result<(), String> {
        let before = s.clone();
        if self.programs.has_file(old) {
            s.renamed.push((old.into(), new.into()));
        }
        s.through.follow(old, new);
        if let Err(e) = change(s).and_then(|()| self.write(s)) {
            tracing::warn!("{old} stays as it is: {e}");
            *s = before;
            return Err(e);
        }
        s.note_moved(old, new);
        self.programs.book().follow(old, new);
        self.save_renamed(s);
        Ok(())
    }

    /// A job of TorBox becomes one download for each file, by the same rule: written down with the jobs first, then in the submission.
    pub(super) fn part_job(&self, s: &mut Store, parted: super::Parted, change: impl FnOnce(&mut Store)) -> Result<(), String> {
        let before = s.clone();
        s.parted.push(parted.clone());
        change(s);
        if let Err(e) = self.write(s) {
            *s = before;
            return Err(e);
        }
        self.programs.book().parted(&parted); self.save_renamed(s);
        Ok(())
    }

    /// The ids of a submission's files are known. Between two changes of an id, never during one: it is told of the one before, and the
    /// next one finds the file (#489).
    fn program_added(&self, id: &str, ids: &[(usize, String)], errors: &[(usize, String, bool)]) {
        let mut s = self.store();
        self.programs.book().added(id, ids, errors);
        if self.programs.save().is_ok() { self.save_renamed(&mut s); }
    }

    fn save_renamed(&self, s: &mut Store) {
        let adding = self.programs.book().adding.is_some();
        if !(s.renamed.is_empty() && (adding || s.parted.is_empty())) && self.programs.save().is_ok() {
            s.renamed.clear(); if !adding { s.parted.clear(); }
        }
    }

    /// What the last run wrote down with the downloads only. One the programs' list has already changes nothing.
    pub(super) fn follow_renamed(&self) {
        let mut s = self.store();
        for (old, new) in &s.renamed {
            self.programs.book().follow(old, new);
        }
        for p in &s.parted {
            self.programs.book().parted(p);
        }
        self.save_renamed(&mut s);
    }

    /// Writes down how the programs' files stand, before the engine forgets them.
    pub(super) async fn follow_programs(&self) {
        self.save_renamed(&mut self.store());
        self.finish_lists().await;
        self.hand_copies();
        let _ = self.look_at(None, false).await;
    }

    /// What the open files of this submission do now, or of all of them.
    /// Builds the submission view under the same store -> book lock so a move cannot split look and view (#461).
    async fn look_at(&self, only: Option<&str>, failed_too: bool) -> Result<(HashMap<String, Live>, Option<Value>), String> {
        let asked = self.programs.open_ids(only, failed_too);
        if asked.is_empty() {
            let lives = HashMap::new();
            let view = only.map(|id| self.programs.told(id, &lives));
            return Ok((lives, view));
        }
        let read = Instant::now();
        let rows = if asked.iter().any(|i| !i.starts_with("job-")) { self.everything().await? } else { Vec::new() };
        if let Some(id) = only {
            self.read_files(id, &rows).await;
        }
        let led = self.led_elsewhere(&rows).await;
        let copies = self.copies_for(only);
        let running = waiting::running(&rows);
        let asking: HashSet<String> = self.captchas.lock().unwrap_or_else(|e| e.into_inner()).iter().map(|c| c.job.clone()).collect();
        let turn = self.turn();
        let (lives, view, changed) = {
            // A download changes its id under this lock, here and in the submissions: it is in one of the two lists.
            let s = self.store();
            let on_the_way = self.on_the_way();
            let mut b = self.programs.book();
            let mut ids = b.open_ids(only, failed_too);
            ids.retain(|id| !led.contains(gid_of(id)));
            let gids: HashSet<String> = ids.iter().map(|id| gid_of(id).to_string()).collect();
            let mut seen: HashMap<String, Seen> = HashMap::new();
            for d in &rows {
                let Some(gid) = d["gid"].as_str().filter(|g| gids.contains(*g) && !s.replaced.contains(*g)) else { continue };
                let mut row = from_engine(d);
                row.read = Some(read);
                if let Some(kept) = s.torrent(gid) {
                    row.files.iter_mut().for_each(|f| f.own = kept.whole || kept.own.contains(&f.index));
                }
                // DL-36, DL-46: a page that came in place of the file is passed over, and what passes is tried again.
                let goes_on = match row.live.state {
                    "complete" => s.page_instead(gid, d),
                    "failed" if self.magnets.held(gid) => {
                        (row.live.state, row.error) = ("paused", String::new());
                        row.live.metadata_paused = !is_described(d);
                        None
                    }
                    "failed" => self.coming_back(&s, d),
                    _ => None,
                };
                if let Some(note) = goes_on {
                    (row.live.state, row.live.note, row.live.retry_at, row.error) = ("waiting", note, self.magnets.next(gid), String::new());
                }
                if let Some(note) = waiting::behind(&running, d) {
                    row.live.note = note;
                }
                row.live.torbox = s.downloads.get(gid).map(|h| matches!(h.source, Source::TorBox { .. }));
                row.live.with_account = s.downloads.get(gid).is_some_and(|h| !h.account_user.is_empty());
                seen.insert(gid.to_string(), row);
            }
            let at = now();
            for (j, by) in s.jobs.iter().map(|j| (j, None)).chain(s.through.rows(&s.jobs)).filter(|(j, _)| ids.contains(&j.id)) {
                let failed = j.step == Step::Failed;
                // One that joined another does what that one does.
                let first = by.unwrap_or(j);
                let held = first.torbox_on_hold();
                let state = if failed { "failed" } else if held || j.paused || first.paused { "paused" } else if asking.contains(&j.id) { "needs_owner" } else { "waiting" };
                let torbox = !matches!(j.work, super::Work::File { source: Source::Host { .. } | Source::Direct { .. } });
                let live = Live { state, speed: if state == "waiting" { first.remote_speed(at) } else { 0 }, torbox: Some(torbox), with_account: !j.account_user.is_empty(), priority: String::new(), free: false, metadata_paused: state == "paused", note: if failed { String::new() } else { first.row_note(on_the_way.contains(&first.id), &turn) }, retry_at: if first.after > at { first.after } else { 0 }, phase: if state == "waiting" || held { first.torbox_phase() } else { None } };
                seen.insert(j.id.clone(), Seen { live, name: if j.unnamed { String::new() } else { j.name.clone() }, size: j.size, done: first.done(), error: if failed { j.note.clone() } else { String::new() }, read: Some(read), ..Default::default() });
            }
            // The engine forgets at its start what it finished: the finish history still knows. Not read, it is asked at the next look.
            // Nor is one judged whose new id is not written down yet: it may run under that (#493).
            let there = |seen: &HashMap<String, Seen>, id: &str| seen.get(gid_of(id)).is_some_and(|has| index_of(id).is_none_or(|n| has.has_file(n)));
            ids.retain(|id| {
                if s.moving.contains_key(gid_of(id)) && !seen.contains_key(gid_of(id)) {
                    return false;
                }
                if there(&seen, id) || id.starts_with("job-") || s.replaced.contains(gid_of(id)) {
                    return true;
                }
                // A torrent of one file, and one of an earlier version, is there as a whole only.
                let whole = |r| if matches!(r, Ok(None)) && index_of(id).is_some() { self.finished.file(gid_of(id)) } else { r };
                match whole(self.finished.file(id)) {
                    Ok(Some((path, name, size))) => {
                        let asked = self.finished.asked(id).or_else(|| self.finished.asked(gid_of(id))).unwrap_or_default();
                        seen.insert(id.clone(), Seen { live: Live { state: "complete", ..Default::default() }, name, path, asked, size, done: size, ..Default::default() });
                        true
                    }
                    Ok(None) => true,
                    Err(_) => false,
                }
            });
            for (id, has) in &mut seen {
                has.placed = copies.get(gid_of(id)).cloned().unwrap_or_default();
            }
            // Off the list and out of the history, what is known of its copy still tells.
            for (id, of) in ids.iter().filter(|id| !seen.contains_key(*id) && !there(&seen, id)).filter_map(|id| Some((id.clone(), copies.get(gid_of(id))?.clone()))).collect::<Vec<_>>() {
                let index = index_of(&id).unwrap_or(super::torbox::ALONE);
                if of.iter().any(|(n, _)| *n == index) {
                    seen.insert(id, Seen { live: Live { state: "complete", ..Default::default() }, placed: of, ..Default::default() });
                }
            }
            let (lives, changed) = b.look(&ids, &seen, Instant::now());
            b.notice(&lives);
            let view = only.map(|id| b.told(id, &lives));
            (lives, view, changed)
        };
        if changed {
            let _ = self.programs.save();
        }
        Ok((lives, view))
    }

    /// PROG-03: the submission these links were given for before, if any.
    pub async fn program_find(&self, o: &Order) -> Result<Value, String> {
        let known = self.programs.book().known(o).map(|s| s.map(|s| s.id.clone()));
        match known {
            Ok(Some(id)) => self.program_status(&id).await,
            Ok(None) => Ok(json!({})),
            Err(()) => Ok(refused("key_used", "This key was used for other links or another folder.")),
        }
    }

    /// Native submission replay must also agree with the selector, independently of the caller's fingerprint.
    pub async fn program_find_selected(&self, o: &Order, exact: Option<&super::TorrentSelect>) -> Result<Value, String> {
        let mismatch = self.programs.book().known(o).ok().flatten().is_some_and(|s| {
            s.parts.iter().find_map(|p| p.torrent_select.as_ref()) != exact
        });
        if mismatch {
            return Ok(refused("key_used", "This key was used with a different torrent selection."));
        }
        self.program_find(o).await
    }

    pub async fn program_add(self: Arc<Self>, o: Order, links: Vec<Option<Found>>, torbox: bool, torbox_links: Option<Vec<usize>>) -> Result<Value, String> {
        let _one = self.programs.one.lock().await;
        let known = self.program_find(&o).await?;
        if let Some(k) = known.as_object().filter(|k| !k.is_empty()) {
            // Another request with this key was first.
            let mut k = k.clone();
            k.insert("repeated".into(), json!(true));
            return Ok(Value::Object(k));
        }
        let Some(mut links) = links.into_iter().collect::<Option<Vec<Found>>>().filter(|l| !l.is_empty()) else {
            return Ok(refused("not_added", "The list of links is no longer kept; send the request again."));
        };
        if links.len() > MAX_FILES {
            return Ok(refused("too_many", "These links lead to more than 256 links."));
        }
        let scope = if torbox { self.scope(true).await } else { Default::default() };
        for f in &mut links { super::torbox::settle_torbox(f, &scope); }
        // PROG: mirrors serve the file they belong to; they are no files of their own.
        let files: Vec<Found> = links.iter().filter(|f| !f.mirror).cloned().collect();
        if files.is_empty() {
            return Ok(refused("not_added", "These links do not lead to any files."));
        }
        if links.iter().any(|f| !matches!(f.kind, Kind::Direct | Kind::Host(_)) && !(torbox && f.kind == Kind::TorBoxOnly && f.torbox)) {
            return Ok(refused("not_supported", "Only http, https and ftp links to files are taken."));
        }
        if torbox_links.is_some_and(|told| files.iter().enumerate().filter(|(_, f)| torbox && f.torbox).map(|(i, _)| i).ne(told)) {
            return Ok(refused("route_changed", "The TorBox route for these files has changed meanwhile; nothing was added."));
        }
        let mut plan = Plan { dir: Some(o.folder.clone()), plain: true, start: "now".into(), by_program: true, torbox, ..Default::default() };
        let id = self.programs.book().begin(o, &files);
        if let Err(e) = self.programs.save() {
            let mut b = self.programs.book();
            b.submissions.retain(|s| s.id != id);
            b.adding = None;
            return Ok(refused("not_added", &format!("Pathweft could not write its files: {e}")));
        }
        if torbox { plan.asked = (0..files.len()).map(|n| (n, super::Asked { mark: lists::mark(&id, n), upload: false, choose: false, torrent_select: None })).collect(); }
        let mut number = 0;
        let numbered = links.into_iter().map(|f| {
            // A mirror has no number: what it answers belongs to its file.
            let n = if f.mirror { usize::MAX } else { number };
            number += usize::from(!f.mirror);
            (n, Some(f))
        });
        let added = self.add(numbered.collect(), plan).await;
        self.programs.book().joined(&id, &added.joined);
        self.program_added(&id, &added.ids, &added.errors);
        let mut out = self.after_change(&id).await?;
        if let Some(trouble) = added.account_trouble {
            out["account_trouble"] = json!(trouble);
        }
        Ok(out)
    }

    /// The submission after something was done to it: an engine that does not answer now must not read as "nothing was done".
    async fn after_change(&self, id: &str) -> Result<Value, String> {
        match self.look_at(Some(id), true).await {
            Ok((_, Some(view))) => Ok(view),
            _ => Ok(self.programs.told(id, &HashMap::new())),
        }
    }

    pub async fn program_status(&self, id: &str) -> Result<Value, String> {
        let (_, view) = self.look_at(Some(id), true).await?;
        Ok(view.unwrap_or_else(|| self.programs.told(id, &HashMap::new())))
    }

    /// PROG-05: a program that lost the id finds its submission by its own key.
    pub fn program_by_key(&self, program: &str, key: &str) -> Option<String> {
        self.programs.book().submissions.iter().rev().find(|s| !program.is_empty() && s.program == program && s.key == key).map(|s| s.id.clone())
    }

    /// PROG-07: pause, resume or cancel all files of a submission or the named ones (from 1).
    pub async fn program_change(&self, id: &str, action: &str, files: &[usize]) -> Result<Value, String> {
        // While a submission is let go, nothing it was told is overtaken by that.
        let _one = self.programs.one.lock().await;
        self.settle_choices().await;
        if !files.is_empty() {
            self.name_files().await; // a number means a file once these are known (#769)
        }
        // "delete" is a cancel that takes the files too, of a torrent whose other files stay (TORR-08).
        let (action, delete) = if action == "delete" { ("cancel", true) } else { (action, false) };
        let (lives, _) = self.look_at(Some(id), true).await?;
        let of = self.programs.book().submissions.iter().find(|s| s.id == id).cloned();
        let items: Vec<Item> = of.as_ref().map(|s| s.items.clone()).unwrap_or_default();
        let meant = self.programs.book().meant(id, files);
        let (rows, only_shown) = match meant { Ok(all) => all, Err(why) => return Ok(why) };
        let number = |at: usize| of.as_ref().map_or(at + 1, |s| s.number(at));
        let (all, files) = (files.is_empty(), &rows[..]);
        let mut errors: Vec<Value> = only_shown.iter().map(|n| json!({ "number": n, "message": waiting::CHOOSE_FIRST })).collect();
        let (mut off, mut held, mut stopped) = (Vec::new(), Vec::new(), Vec::new());
        let named = |at: usize| all || files.contains(&at);
        let saved_holds: HashSet<_> = if action == "resume" {
            let s = self.store();
            s.jobs.iter().map(|j| (j, None)).chain(s.through.rows(&s.jobs))
                .filter(|(j, by)| by.unwrap_or(j).torbox_on_hold()).map(|(j, _)| j.id.clone()).collect()
        } else { HashSet::new() };
        // A file of a torrent is paused, resumed and let go by itself (TORR-06, TORR-08).
        let mut apart = self.change_parts(id, action, delete, items.iter().enumerate().filter(|(at, i)| named(*at) && !saved_holds.contains(&i.id)).collect()).await;
        // Files of one torrent share a download: it is told once.
        let mut told: HashMap<&str, Result<(), String>> = HashMap::new();
        for (at, i) in items.iter().enumerate().filter(|(at, _)| named(*at)) {
            if saved_holds.contains(&i.id) {
                errors.push(json!({ "number": number(at), "message": "The saved TorBox download is on hold" }));
                continue;
            }
            let state = lives.get(&i.id).map_or("waiting", |l| i.state_in(l));
            if action == "resume" && i.file == 0 && !i.id.starts_with("job-") && matches!(i.state, State::Open | State::Failed)
                && of.as_ref().and_then(|s| s.parts.get(i.part)).is_some_and(|p| p.choose && p.torrent_select.is_some()) {
                let result = if i.state == State::Failed && of.as_ref().and_then(|s| s.parts.get(i.part)).is_some_and(|p| p.selection_failed) {
                    Err(i.error.clone())
                } else if of.as_ref().and_then(|s| s.parts.get(i.part)).is_some_and(|p| p.joined) {
                    Ok(true)
                } else {
                    match self.rpc.tell_status(&i.id).await {
                        Ok(d) => self.resume_exact_metadata(&i.id, &d).await.map(|new| new.is_some()),
                        Err(e) => Err(e),
                    }
                };
                match result {
                    Ok(true) => self.programs.book().resumed(id, at),
                    Ok(false) => errors.push(json!({ "number": number(at), "message": "Verifying selected torrent path" })),
                    Err(e) => errors.push(json!({ "number": number(at), "message": e })),
                }
                continue;
            }
            // It has no files of its own in that download yet: whoever has some goes on with them.
            if i.state == State::Open && matches!(action, "pause" | "resume") && of.as_ref().is_some_and(|s| s.stands_by(i)) {
                match action {
                    "pause" => self.programs.book().paused(id, at),
                    _ if of.as_ref().is_some_and(|s| s.holds_place(i)) => errors.push(json!({ "number": number(at), "message": waiting::CHOOSE_FIRST })),
                    _ => self.programs.book().resumed(id, at),
                }
                continue;
            }
            if let Some(done) = apart.remove(&at) {
                match (done, action) {
                    (Err(message), _) => errors.push(json!({ "number": number(at), "message": message })),
                    (Ok(()), "cancel") => off.push(number(at)),
                    (Ok(()), "pause") => { self.programs.book().paused(id, at); held.push(number(at)); if state != "paused" { stopped.push(number(at)) } }
                    _ => self.programs.book().resumed(id, at),
                }
                continue;
            }
            let stays = !i.id.is_empty() && items.iter().enumerate().any(|(n, o)| o.id == i.id && !named(n) && !matches!(o.state, State::Cancelled));
            let before = told.get(i.id.as_str()).filter(|_| !i.id.is_empty() && !(action == "cancel" && stays)).cloned();
            let apart = if action == "cancel" { None } else { of.as_ref().and_then(|s| touch::not_alone(s, at, files, action)) };
            let done = match (action, i.state) {
                (_, State::Uncertain) => Err("It is not known whether this file was added; look at the list of downloads".into()),
                (_, State::Complete | State::Cancelled) => Ok(()),
                ("resume", State::Failed) if of.as_ref().and_then(|s| s.parts.get(i.part)).is_some_and(|p| p.selection_failed) => Err(i.error.clone()),
                ("resume", State::Failed) if i.id.is_empty() => Err("It was never added; submit it again with another key".into()),
                // Somebody else goes on with it: only this submission lets go.
                ("cancel", _) if !i.id.is_empty() && self.programs.uses(&i.id, id) => { self.programs.cancelled(id, at, &i.id); Ok(()) }
                ("cancel", _) if i.id.is_empty() => { self.programs.cancelled(id, at, ""); Ok(()) }
                ("cancel", _) if before == Some(Ok(())) => { self.programs.cancelled(id, at, &i.id); Ok(()) }
                _ if apart.is_some() => Err(apart.unwrap_or_default()),
                (_, State::Open | State::Failed) if before.is_some() => before.unwrap_or(Ok(())),
                ("pause", State::Open) => match self.hold_choices(Some(&i.id)).await {
                    Ok(held) if state != "paused" => self.pause_one(&i.id, true).await.map_err(|e| if held > 0 { format!("The new choice of files does not start it by itself any more, but the pause was not confirmed: {e}") } else { e }),
                    r => r.map(|_| ()),
                },
                ("resume", State::Open) if of.as_ref().is_some_and(|s| s.waits_now(i, lives.get(&i.id))) => Err(waiting::CHOOSE_FIRST.into()),
                ("resume", State::Open) if state == "paused" => self.pause_one(&i.id, false).await,
                ("resume", State::Failed) if i.id.starts_with("job-") => self.pause_one(&i.id, false).await,
                ("resume", State::Failed) => self.try_again(&i.id).await.map(|_| ()),
                ("cancel", _) => match self.cancel_file(id, at, i, stays).await {
                    Ok(()) => { off.push(number(at)); self.programs.cancelled(id, at, &i.id); Ok(()) }
                    Err(e) => Err(e),
                },
                _ => Ok(()),
            };
            if matches!(i.state, State::Open | State::Failed) {
                told.entry(&i.id).or_insert_with(|| done.clone());
            }
            match done {
                Ok(()) if action == "resume" => self.programs.book().resumed(id, at),
                Ok(()) if action == "pause" => {
                    self.programs.book().paused(id, at);
                    self.programs.book().paused_alone(id, at);
                    held.push(number(at));
                    if i.state == State::Open && state != "paused" && !i.id.starts_with("job-") {
                        stopped.push(number(at));
                    }
                }
                Ok(()) => {}
                Err(message) => errors.push(json!({ "number": number(at), "message": message })),
            }
        }
        // The engine writes first: what the submission calls cancelled must not come back with an older session.
        if self.rpc.save_session().await.is_err() {
            errors.extend(off.iter().map(|n| json!({ "number": n, "message": "It is off the list, but the downloads service could not write that down; after a restart it may be there again" })));
            errors.extend(stopped.iter().map(|n| json!({ "number": n, "message": "It is paused, but the downloads service could not write that down; after a restart it may go on" })));
        }
        if self.programs.save().is_err() {
            errors.extend(off.iter().chain(&held).map(|n| json!({ "number": n, "message": "Pathweft could not write its files; after a restart this may be undone" })));
        }
        let mut now = self.after_change(id).await?;
        now["errors"] = json!(errors);
        Ok(now)
    }

    pub(super) async fn engine_does(&self, method: &str, gid: &str) -> Result<(), String> {
        self.rpc.call_checked(method, vec![json!(gid)]).await.map(|_| ()).map_err(waiting::said)
    }

    async fn pause_one(&self, id: &str, paused: bool) -> Result<(), String> {
        if !id.starts_with("job-") {
            // A magnet that failed waits for its next try (#984).
            if paused {
                return if self.magnets.hold(Some(id)) > 0 { Ok(()) } else { self.engine_does("aria2.pause", id).await };
            }
            if self.magnets.held(id) {
                return self.try_again(id).await.map(|_| ());
            }
            return if self.resume_or_leave(id).await? { Err(waiting::CHOOSE_FIRST.into()) } else { Ok(()) };
        }
        if !paused && self.programs.torbox_waits().contains_key(id) { return Err(Self::PROGRAM_CHOICE_REQUIRED.into()); }
        if self.pause_shared_job(id, paused)? || self.pause(Some(id), paused)? > 0 { Ok(()) } else { Err("It is being handed over this moment; try again".into()) }
    }

    /// Off the list; what was downloaded so far stays in its folder.
    async fn cancel_one(&self, id: &str) -> Result<(), String> {
        if id.starts_with("job-") {
            if self.leave_shared_job(id) { return Ok(()) }
            return if self.remove(id) { Ok(()) } else { Err("It is being handed over this moment; try again".into()) };
        }
        // Nothing adds it again while it is taken away.
        let _reservation = self.reserve_replacement(id).ok_or("It is being added again this moment; try again")?;
        if self.rpc.tell_status(id).await?["status"] == "error" {
            return self.rpc.remove_download_result(id).await;
        }
        if let Err(e) = self.engine_does("aria2.remove", id).await {
            // It may have failed by itself in the meantime.
            let failed = self.rpc.tell_status(id).await.is_ok_and(|s| s["status"] == "error");
            return if failed { self.rpc.remove_download_result(id).await } else { Err(e) };
        }
        // The engine takes a moment to stop it; the row goes once it has.
        for _ in 0..20 {
            if self.rpc.remove_download_result(id).await.is_ok() {
                break;
            }
            tokio::time::sleep(Duration::from_millis(100)).await;
        }
        Ok(())
    }
}

impl Programs {
    fn told(&self, id: &str, lives: &HashMap<String, Live>) -> Value {
        self.book().told(id, lives)
    }

    fn cancelled(&self, submission: &str, at: usize, id: &str) {
        let mut b = self.book();
        if let Some(i) = b.submissions.iter_mut().find(|s| s.id == submission).and_then(|s| s.items.get_mut(at)).filter(|i| i.id == id) {
            i.state = State::Cancelled;
            i.error.clear();
        }
    }
}

#[cfg(test)]
impl Programs {
    /// A saved submission of one file that has this id in the lists.
    pub(super) fn with_file(&self, id: &str) -> String {
        let mut f = Found::default();
        (f.url, f.size) = ("https://files.example/f.zip".into(), Some(100_000));
        let mut b = self.book();
        let sub = b.begin(Order { program: "p1".into(), name: "Example".into(), key: "k".into(), fingerprint: "f".into(), folder: "D:/Out".into() }, &[f]);
        b.added(&sub, &[(0, id.into())], &[]);
        drop(b);
        self.save().unwrap();
        sub
    }

    pub(super) fn file_id(&self) -> String {
        self.book().submissions[0].items[0].id.clone()
    }
}
