//! The files of one torrent, each by itself (docs/DOWNLOADS-TORRENTS.md): chosen, paused, let go, cleared and put first without touching the
//! others. What the engine cannot know, whose choice a file is and where else it is wanted, is kept in links.json.

use super::replacement::not_there;
use super::torrent_add::Request;
use super::torrent_copies::Copy;
use super::{Links, Store, key_of, plain_error};
use crate::rpc_client::CallError;
use serde::{Deserialize, Serialize};
use serde_json::{Map, Value, json};
use std::collections::{BTreeMap, BTreeSet};
use std::path::{Path, PathBuf};
use std::sync::atomic::AtomicBool;
use std::time::Duration;
use tokio::sync::Notify;

pub(in crate::links) mod evidence;
mod let_go;

pub(super) const SELECT: &str = "select-file";
pub(super) const PLACES: &str = "pathweft-file-places";
pub(super) const PAUSED: &str = "pathweft-file-pause";
pub(super) const PRIORITY: &str = "pathweft-file-priority";
const KEYS: &[&str] = &["gid", "status", "infoHash", "seeder", "dir", "bittorrent", "errorMessage", "pathweftChoose", "pathweftFiles", "pathweftListed", "stopping"];
const GONE: &str = "It is no longer in the list as it was; look at the list again";
pub(super) const LOST: &str = "The engine's answer was lost; look at the list";
const UNSAVED: &str = "The list of downloads could not be saved, so nothing was changed";

/// One file of a torrent, `<gid>#<index>`; the index counts from 1, as in select-file.
#[derive(Debug, Clone, PartialEq, Eq, Hash)]
pub(super) struct FileId {
    pub gid: String,
    pub index: usize,
}

impl FileId {
    pub fn parse(id: &str) -> Option<Self> {
        let (gid, index) = id.split_once('#')?;
        let index = index.parse().ok().filter(|n| *n > 0)?;
        (!gid.is_empty()).then(|| Self { gid: gid.into(), index })
    }
}

impl std::fmt::Display for FileId {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "{}#{}", self.gid, self.index)
    }
}

/// A file that is wanted, where, and whether the owner himself chose it.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub(super) struct Want {
    pub index: usize,
    pub place: Option<PathBuf>,
    pub own: bool,
}

#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub(super) struct Wanted {
    /// The download that has them now: another one when the torrent had ended.
    pub gid: String,
    pub added: Vec<usize>,
    pub present: Vec<usize>,
}

/// A chosen file. `state`: waiting, running, paused, complete or error.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub(super) struct TorrentFile {
    pub index: usize,
    pub name: String,
    pub place: PathBuf,
    pub length: u64,
    pub done: u64,
    pub state: &'static str,
    pub error: String,
    pub priority: String,
    pub own: bool,
    /// What is at its place is of this download (#971).
    pub claimed: bool,
    /// The place that was asked for, while the engine gave it another name because of a file that was there (#980).
    pub asked: Option<PathBuf>,
}

impl TorrentFile {
    /// Whether this is the file that was asked for at `place`.
    pub(super) fn is_for(&self, place: &Path) -> bool {
        let same = |at: &Path| key_of(&at.to_string_lossy()) == key_of(&place.to_string_lossy());
        same(&self.place) || self.asked.as_deref().is_some_and(same)
    }
}

/// What is kept of a torrent beside the engine's list.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub(super) struct Kept {
    /// Empty while the engine is asked to add it.
    #[serde(default)]
    pub gid: String,
    #[serde(default)]
    pub hash: String,
    #[serde(default, skip_serializing_if = "BTreeSet::is_empty")]
    pub own: BTreeSet<usize>,
    /// The owner took all of its files.
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub whole: bool,
    /// What a link list of his chose is among his files, or was once.
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub listed: bool,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub copies: Vec<Copy>,
    /// Finished files that were taken off the list.
    #[serde(default, skip_serializing_if = "BTreeSet::is_empty")]
    pub cleared: BTreeSet<usize>,
    /// Files let go after the download had ended: the engine changes no choice of such a one.
    #[serde(default, skip_serializing_if = "BTreeSet::is_empty")]
    pub gone: BTreeSet<usize>,
    /// Adds that came before the names of the files, the first one first.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub requests: Vec<Request>,
}

impl Kept {
    fn is_empty(&self) -> bool {
        !self.whole && !self.listed && self.own.is_empty() && self.copies.is_empty() && self.cleared.is_empty() && self.gone.is_empty() && self.requests.is_empty()
    }

    pub(super) fn owns(&self, index: usize) -> bool {
        self.whole || self.own.contains(&index)
    }

    fn hides(&self, index: usize) -> bool {
        self.cleared.contains(&index) || self.gone.contains(&index)
    }

    /// Notes what is wanted; a file that lies elsewhere already, `there`, gets the new place as a copy.
    pub(super) fn want(&mut self, wants: &[Want], there: &[TorrentFile]) {
        for w in wants {
            self.cleared.remove(&w.index);
            self.gone.remove(&w.index);
            if w.own {
                self.own.insert(w.index);
            }
            let (Some(place), Some(file)) = (&w.place, there.iter().find(|f| f.index == w.index)) else { continue };
            if let Some(c) = self.copies.iter_mut().find(|c| c.is(w.index, place)) {
                c.own |= w.own;
                // Asked for again: one that failed is tried again, and one that is off the disk made anew.
                c.error.clear();
                c.made &= c.place().exists();
            } else if !file.is_for(place) {
                self.copies.push(Copy::new(w.index, place.clone(), file, w.own));
            }
        }
    }

    pub(super) fn show(&mut self, files: impl Iterator<Item = usize>) {
        for n in files {
            self.cleared.remove(&n);
            self.gone.remove(&n);
        }
    }

    pub(super) fn ask(&mut self, request: Request) {
        if !self.requests.contains(&request) {
            self.requests.push(request);
        }
    }

    fn take_in(&mut self, other: Self) {
        self.whole |= other.whole;
        self.listed |= other.listed;
        self.cleared.retain(|n| !other.own.contains(n));
        self.gone.retain(|n| !other.own.contains(n));
        // What one side has and shows, the other one does not hide.
        let shown = |t: &Self, n: usize| t.owns(n) && !t.hides(n);
        let (cleared, gone): (Vec<usize>, Vec<usize>) = (other.cleared.iter().copied().filter(|n| !shown(self, *n)).collect(), other.gone.iter().copied().filter(|n| !shown(self, *n)).collect());
        self.cleared.extend(cleared);
        self.gone.extend(gone);
        self.own.extend(other.own);
        other.requests.into_iter().for_each(|r| self.ask(r));
        if self.whole {
            self.own.clear();
        }
        for c in other.copies {
            if !self.copies.iter().any(|have| have.is(c.index, &c.path)) {
                self.copies.push(c);
            }
        }
    }

    fn let_go(&mut self, files: &[usize]) {
        self.own.retain(|n| !files.contains(n));
        self.cleared.retain(|n| !files.contains(n));
        self.copies.retain(|c| !files.contains(&c.index) || c.made);
    }
}

#[derive(Default)]
pub(super) struct Torrents {
    /// One change of a torrent's files at a time: each reads the whole choice and writes it back.
    pub(super) turn: tokio::sync::Mutex<()>,
    /// There may be copies to make.
    pub(super) copies: Notify,
    pub(super) stop: AtomicBool,
    /// Downloads that got requests without names and may know the names by now.
    pub(super) unplaced: std::sync::Mutex<Vec<String>>,
}

impl Store {
    /// By its id: an earlier version may have left several downloads of one torrent, each with files of its own (TORR-11).
    pub(super) fn torrent(&self, gid: &str) -> Option<&Kept> {
        self.torrents.iter().find(|t| !gid.is_empty() && t.gid == gid)
    }

    /// What was kept while the engine was asked to add a torrent belongs to this download.
    pub(super) fn adopt(&mut self, gid: &str, hash: &str) {
        while let Some(at) = self.torrents.iter().position(|t| t.gid.is_empty() && !hash.is_empty() && t.hash.eq_ignore_ascii_case(hash)) {
            let new = self.torrents.remove(at);
            self.torrent_mut(gid, hash).take_in(new);
        }
    }

    /// `old` goes on as `new`.
    pub(super) fn torrent_goes_on(&mut self, old: &str, new: &str) {
        if let Some(at) = self.torrents.iter().position(|t| old != new && !old.is_empty() && t.gid == old) {
            let was = self.torrents.remove(at);
            let hash = was.hash.clone();
            self.torrent_mut(new, &hash).take_in(was);
        }
    }

    /// `old` joined the download `new`, whose files are `there`. What one of them wants and shows stays in the list, and a file that both
    /// have is copied to the place where `old` wanted it (#972, #973).
    pub(super) fn torrent_joins(&mut self, old: &str, new: &str, had: &[Want], there: &[TorrentFile]) {
        let hidden = |n: usize| self.torrent(new).is_some_and(|t| t.hides(n));
        let shown: Vec<usize> = there.iter().map(|f| f.index).filter(|n| !hidden(*n)).collect();
        // Asked for by name now.
        self.torrents.iter_mut().filter(|t| t.gid == old).for_each(|t| t.requests.clear());
        self.torrent_goes_on(old, new);
        let t = self.torrent_mut(new, "");
        t.show(shown.into_iter());
        t.want(had, there);
        if t.whole {
            t.own.clear();
        }
        t.copies.retain(|c| !there.iter().any(|f| c.index == f.index && f.is_for(&c.path)));
        // Of what is complete by now the engine tells nothing any more.
        t.complete(&there.iter().filter(|f| f.state == "complete").collect::<Vec<_>>());
        self.torrents.retain(|t| !t.is_empty());
    }

    fn torrent_mut(&mut self, gid: &str, hash: &str) -> &mut Kept {
        let at = self.torrents.iter().position(|t| t.gid == gid && (!gid.is_empty() || t.hash.eq_ignore_ascii_case(hash)));
        let at = at.unwrap_or_else(|| {
            self.torrents.push(Kept::default());
            self.torrents.len() - 1
        });
        let t = &mut self.torrents[at];
        if !gid.is_empty() {
            t.gid = gid.into();
        }
        if !hash.is_empty() {
            t.hash = hash.into();
        }
        t
    }

    /// For the page: `{ gid: { cleared, own, copies, errors } }`, only of torrents that have any of it.
    pub(super) fn torrents_told(&self) -> Map<String, Value> {
        self.torrents.iter().filter(|t| !t.gid.is_empty() && !t.is_empty()).map(|t| {
            let (mut copies, mut errors) = (BTreeMap::<String, Vec<&Path>>::new(), BTreeMap::new());
            for c in &t.copies {
                copies.entry(c.index.to_string()).or_default().push(c.place());
                if !c.error.is_empty() {
                    errors.insert(c.index.to_string(), &c.error);
                }
            }
            let cleared: BTreeSet<usize> = t.cleared.union(&t.gone).copied().collect();
            (t.gid.clone(), json!({ "cleared": cleared, "own": t.own, "whole": t.whole, "copies": copies, "errors": errors }))
        }).collect()
    }
}

fn number(v: &Value) -> u64 {
    v.as_u64().or_else(|| v.as_str()?.parse().ok()).unwrap_or(0)
}

/// The chosen files in a row of the engine.
pub(super) fn chosen(d: &Value) -> Vec<TorrentFile> {
    let status = d["status"].as_str().unwrap_or("");
    d["pathweftFiles"]["selected"].as_array().into_iter().flatten().map(|f| {
        let text = |name: &str| f[name].as_str().unwrap_or("").to_string();
        let (length, done, mut error) = (number(&f["length"]), number(&f["completedLength"]), text("error"));
        // Its bytes can all be there and not in its own file: that one could not be written.
        let state = if done >= length && f["delivered"] != false && d["bittorrent"]["info"].is_object() {
            "complete"
        } else if !error.is_empty() || matches!(status, "error" | "removed") {
            "error"
        } else if f["paused"] == true || status == "paused" {
            "paused"
        } else if status == "active" {
            "running"
        } else {
            "waiting"
        };
        if state == "error" && error.is_empty() {
            error = d["errorMessage"].as_str().unwrap_or("").into();
        }
        let priority = Some(text("priority")).filter(|p| !p.is_empty()).unwrap_or_else(|| "normal".into());
        let asked = Some(text("askedPath")).filter(|p| !p.is_empty()).map(|p| PathBuf::from(p.replace('/', "\\")));
        TorrentFile { index: number(&f["index"]) as usize, name: text("name"), place: PathBuf::from(text("path").replace('/', "\\")), length, done, state, error, priority, own: false, claimed: f["claimed"] != false, asked }
    }).collect()
}

fn live(d: &Value) -> bool {
    matches!(d["status"].as_str(), Some("active" | "waiting" | "paused"))
}

pub(super) fn hash(d: &Value) -> &str {
    d["infoHash"].as_str().unwrap_or("")
}

/// `1,3-5` as numbers.
pub(super) fn listed(list: &str) -> BTreeSet<usize> {
    let mut all = BTreeSet::new();
    for part in list.split(',') {
        let (from, to) = part.split_once('-').unwrap_or((part, part));
        if let (Ok(from), Ok(to)) = (from.trim().parse::<usize>(), to.trim().parse::<usize>()) {
            all.extend(from..=to);
        }
    }
    all
}

pub(super) fn list(numbers: impl IntoIterator<Item = usize>) -> String {
    numbers.into_iter().map(|n| n.to_string()).collect::<Vec<_>>().join(",")
}

/// The lines `N=value` of a list by files.
pub(super) fn by_file(lines: &str) -> BTreeMap<usize, String> {
    lines.lines().filter_map(|l| l.split_once('=')).filter_map(|(n, v)| Some((n.trim().parse().ok()?, v.to_string()))).collect()
}

pub(super) fn as_lines(of: &BTreeMap<usize, String>) -> String {
    of.iter().map(|(n, v)| format!("{n}={v}")).collect::<Vec<_>>().join("\n")
}

/// The places of these files, for the engine.
pub(super) fn places<'a>(wants: impl Iterator<Item = &'a Want>) -> String {
    as_lines(&wants.filter_map(|w| Some((w.index, w.place.as_ref()?.to_string_lossy().into_owned()))).collect())
}

fn said(e: CallError) -> String {
    match e {
        CallError::Rejected(m) => plain_error(&m),
        CallError::Uncertain(_) => LOST.into(),
    }
}

fn just_finished(e: &str) -> bool {
    e.contains("is just finished")
}

/// What the engine has set for the files of a download.
struct Set {
    paused: BTreeSet<usize>,
    priority: BTreeMap<usize, String>,
    places: BTreeMap<usize, String>,
}

impl Links {
    async fn torrent_row(&self, gid: &str) -> Result<Value, String> {
        let d = self.rpc.call_checked("aria2.tellStatus", vec![json!(gid), json!(KEYS)]).await.map_err(|e| match e {
            CallError::Rejected(_) => GONE.to_string(),
            CallError::Uncertain(_) => "The engine did not answer".into(),
        })?;
        self.keep_listed(&d)?;
        Ok(d)
    }

    /// The files that a link list of the owner chose are his, from the first look at its torrent on (#966). Once: he can let go of them.
    pub(super) fn keep_listed(&self, d: &Value) -> Result<(), String> {
        let (Some(files), Some(gid)) = (d["pathweftListed"].as_str(), d["gid"].as_str()) else { return Ok(()) };
        if self.store().torrent(gid).is_some_and(|t| t.listed) {
            return Ok(());
        }
        self.keep_torrent(gid, hash(d), |t| {
            t.listed = true;
            if !t.whole {
                t.own.extend(listed(files));
            }
        }).map(|_| ())
    }

    /// An earlier version kept nothing of whose files these are. What no submission has is the owner's; that is written down once, before
    /// anybody can join one of them: every add reads the list first.
    pub(super) async fn know_owners(&self, all: &[Value]) -> Result<(), String> {
        if self.store().owners_known {
            return Ok(());
        }
        let mut his: Vec<(String, String, Option<BTreeSet<usize>>)> = Vec::new();
        for d in all.iter().filter(|d| d["pathweftChoose"] != "true" && !d["pathweftMark"].is_string() && !d["belongsTo"].is_string()) {
            let (Some(gid), Some(hash)) = (d["gid"].as_str(), d["infoHash"].as_str().filter(|h| !h.is_empty())) else { continue };
            if self.programs.has_download(gid) {
                continue;
            }
            let files = if d["bittorrent"]["info"].is_object() {
                Some(chosen(d).iter().map(|f| f.index).collect())
            } else {
                // Its files have no names yet; without a choice he takes all.
                let options = self.rpc.get_option(gid).await.map_err(|_| "The engine did not answer")?;
                Some(listed(options.get(SELECT).and_then(Value::as_str).unwrap_or(""))).filter(|files| !files.is_empty())
            };
            his.push((gid.into(), hash.into(), files));
        }
        let mut s = self.store();
        if s.owners_known {
            return Ok(());
        }
        let before = s.torrents.clone();
        for (gid, hash, files) in his {
            let t = s.torrent_mut(&gid, &hash);
            if t.whole || t.listed || !t.own.is_empty() {
                continue;
            }
            match files {
                Some(files) => t.own = files,
                None => t.whole = true,
            }
        }
        s.torrents.retain(|t| !t.is_empty());
        s.owners_known = true;
        if let Err(e) = self.write(&mut s) {
            tracing::warn!("{e}");
            (s.torrents, s.owners_known) = (before, false);
            return Err(UNSAVED.into());
        }
        Ok(())
    }

    async fn set_for(&self, gid: &str) -> Result<Set, String> {
        let options = self.rpc.get_option(gid).await.map_err(|_| "The engine did not answer")?;
        let text = |name: &str| options.get(name).and_then(Value::as_str).unwrap_or("").to_string();
        Ok(Set { paused: listed(&text(PAUSED)), priority: by_file(&text(PRIORITY)), places: by_file(&text(PLACES)) })
    }

    async fn change_files(&self, gid: &str, change: Value) -> Result<(), CallError> {
        self.rpc.call_checked("aria2.changeOption", vec![json!(gid), change]).await.map(|_| ())
    }

    /// Changes what is kept of a torrent and writes it down, or leaves it as it was. Gives what was there before.
    pub(super) fn keep_torrent(&self, gid: &str, hash: &str, change: impl FnOnce(&mut Kept)) -> Result<Vec<Kept>, String> {
        let mut s = self.store();
        let before = s.torrents.clone();
        change(s.torrent_mut(gid, hash));
        s.torrents.retain(|t| !t.is_empty());
        if s.torrents != before && let Err(e) = self.write(&mut s) {
            tracing::warn!("{e}");
            s.torrents = before;
            return Err(UNSAVED.into());
        }
        Ok(before)
    }

    /// What is kept finds its download.
    pub(super) fn settle_kept(&self, change: impl FnOnce(&mut Store)) {
        let mut s = self.store();
        let before = s.torrents.clone();
        change(&mut s);
        if s.torrents != before && let Err(e) = self.write(&mut s) {
            tracing::warn!("{e}");
        }
    }

    /// The engine did not take it: as it was before.
    pub(super) fn keep_as_before(&self, before: Vec<Kept>) {
        let mut s = self.store();
        s.torrents = before;
        if let Err(e) = self.write(&mut s) {
            tracing::warn!("{e}");
        }
    }

    /// The chosen files of a download, without those that were let go after it had ended.
    pub(super) async fn torrent_files(&self, gid: &str) -> Result<Vec<TorrentFile>, String> {
        let d = self.torrent_row(gid).await?;
        let mut files = chosen(&d);
        let s = self.store();
        if let Some(kept) = s.torrent(gid) {
            files.retain(|f| !kept.gone.contains(&f.index));
            for f in &mut files {
                f.own = kept.owns(f.index);
            }
        }
        Ok(files)
    }

    /// The files that the failed download `gid` wants and shows, each at its place, before it joins `there`.
    pub(super) async fn wanted_by(&self, gid: &str, there: &Value, options: &Map<String, Value>, places: &BTreeMap<usize, String>) -> Result<Vec<Want>, String> {
        let d = self.torrent_row(gid).await?;
        let mut wants: Vec<Want> = if d["bittorrent"]["info"].is_object() {
            chosen(&d).into_iter().map(|f| Want { index: f.index, place: Some(f.place), own: false }).collect()
        } else {
            self.wanted_unnamed(gid, there, options, places).await?
        };
        let s = self.store();
        let kept = s.torrent(gid);
        wants.retain(|w| !kept.is_some_and(|t| t.hides(w.index)));
        for w in &mut wants {
            // One that no program asked for is the owner's.
            w.own |= kept.is_some_and(|t| t.owns(w.index)) || !self.programs.claims(gid, w.index);
        }
        Ok(wants)
    }

    /// The files of a download, also of one that has finished and left the engine: those of `had` then. None when nobody can say it now.
    pub(super) async fn files_in(&self, gid: &str, had: &[Want]) -> Option<Vec<TorrentFile>> {
        match self.rpc.call_checked("aria2.tellStatus", vec![json!(gid), json!(KEYS)]).await {
            Ok(d) => Some(chosen(&d)),
            Err(CallError::Rejected(e)) if not_there(&e) => {
                let mut files = Vec::new();
                for w in had {
                    let id = FileId { gid: gid.into(), index: w.index }.to_string();
                    let asked = self.finished.asked(&id).or_else(|| (had.len() == 1).then(|| self.finished.asked(gid)).flatten()).map(PathBuf::from);
                    let of = match self.finished.file(&id).ok()? {
                        None if had.len() == 1 => self.finished.file(gid).ok()?,
                        of => of,
                    };
                    files.extend(of.map(|(place, name, length)| TorrentFile { index: w.index, name, place: place.into(), length, done: length, state: "complete", error: String::new(), priority: String::new(), own: false, claimed: true, asked }));
                }
                Some(files)
            }
            Err(_) => None,
        }
    }

    /// Widens the choice of a torrent. A file that is there keeps its place and gets a new one as a copy.
    pub(super) async fn want_files(&self, gid: &str, files: &[Want]) -> Result<Wanted, String> {
        let _turn = self.torrents.turn.lock().await;
        let d = self.torrent_row(gid).await?;
        if files.iter().any(|w| w.index == 0 || w.index as u64 > number(&d["pathweftFiles"]["count"])) {
            return Err("It has no file of that number".into());
        }
        if live(&d) {
            match self.widen(gid, &d, files).await? {
                Some(wanted) => return Ok(wanted),
                // It ended this moment. Its row says so soon.
                None => for _ in 0..50 {
                    if !live(&self.torrent_row(gid).await?) {
                        break;
                    }
                    tokio::time::sleep(Duration::from_millis(100)).await;
                },
            }
        }
        self.widen_ended(gid, files, false).await
    }

    /// None when the download is just finished and takes no more files.
    async fn widen(&self, gid: &str, d: &Value, files: &[Want]) -> Result<Option<Wanted>, String> {
        let there = chosen(d);
        let undecided = d["pathweftChoose"] == "true";
        let (present, added): (Vec<&Want>, Vec<&Want>) = files.iter().partition(|w| !undecided && there.iter().any(|f| f.index == w.index));
        let known: &[TorrentFile] = if undecided { &[] } else { &there };
        let before = self.keep_torrent(gid, hash(d), |t| t.want(files, known))?;
        let wanted = Wanted { gid: gid.into(), added: added.iter().map(|w| w.index).collect(), present: present.iter().map(|w| w.index).collect() };
        if !added.is_empty() {
            let mut set = match self.set_for(gid).await {
                Ok(set) => set,
                Err(e) => { self.keep_as_before(before); return Err(e) }
            };
            let select: BTreeSet<usize> = known.iter().map(|f| f.index).chain(wanted.added.iter().copied()).collect();
            for w in &added {
                set.paused.remove(&w.index);
                if let Some(place) = &w.place {
                    set.places.insert(w.index, place.to_string_lossy().into_owned());
                }
            }
            let mut change = json!({ SELECT: list(select), PLACES: as_lines(&set.places), PAUSED: list(set.paused) });
            if undecided {
                change["pause-metadata"] = json!("false");
            }
            match self.change_files(gid, change).await {
                Ok(()) => {}
                Err(CallError::Rejected(e)) => {
                    self.keep_as_before(before);
                    return if just_finished(&e) { Ok(None) } else { Err(plain_error(&e)) };
                }
                // It may have the change: asked for once more nothing is added twice.
                Err(CallError::Uncertain(_)) => return Err(LOST.into()),
            }
            self.place_files_now(gid).await;
            // It had stopped itself with nothing left but files that are paused, or waited for this choice.
            let idle = known.iter().filter(|f| f.state != "complete").all(|f| set_paused(d, f.index));
            if d["status"] == "paused" && idle {
                self.engine_does("aria2.unpause", gid).await?;
            }
            let _ = self.rpc.save_session().await;
        }
        self.torrents.copies.notify_one();
        Ok(Some(wanted))
    }

    /// The torrent has ended: it is added again with what it had and the new files. The engine checks what is there and fetches nothing twice.
    pub(super) async fn widen_ended(&self, gid: &str, files: &[Want], paused: bool) -> Result<Wanted, String> {
        let _reservation = self.reserve_replacement(gid).ok_or("It is being added again this moment; try again")?;
        let d = self.rpc.tell_status(gid).await.map_err(|_| GONE)?;
        let row = self.torrent_row(gid).await?;
        let gone = self.store().torrent(gid).map(|t| t.gone.clone()).unwrap_or_default();
        let there: Vec<TorrentFile> = chosen(&row).into_iter().filter(|f| !gone.contains(&f.index)).collect();
        let (present, added): (Vec<&Want>, Vec<&Want>) = files.iter().partition(|w| there.iter().any(|f| f.index == w.index && f.state == "complete" && f.place.exists()));
        let before = self.keep_torrent(gid, hash(&row), |t| t.want(files, &there))?;
        let mut wanted = Wanted { gid: gid.into(), added: added.iter().map(|w| w.index).collect(), present: present.iter().map(|w| w.index).collect() };
        if !added.is_empty() {
            let magnet = super::shared::magnet_of(&d).ok_or("This torrent cannot be added again")?;
            let mut o = self.kept_options(gid, &d).await?;
            let mut at = by_file(o.get(PLACES).and_then(Value::as_str).unwrap_or(""));
            // One that was chosen before keeps its place, and gets this one as a copy.
            let new = added.iter().filter(|w| !there.iter().any(|f| f.index == w.index));
            at.extend(new.filter_map(|w| Some((w.index, w.place.as_ref()?.to_string_lossy().into_owned()))));
            let mut stay = listed(o.get(PAUSED).and_then(Value::as_str).unwrap_or(""));
            stay.retain(|n| !wanted.added.contains(n));
            let select: BTreeSet<usize> = there.iter().map(|f| f.index).chain(wanted.added.iter().copied()).collect();
            o.insert(SELECT.into(), json!(list(select)));
            o.insert(PLACES.into(), json!(as_lines(&at)));
            o.insert(PAUSED.into(), json!(list(stay)));
            if paused {
                o.insert("pause".into(), json!("true"));
            }
            match self.move_in_engine(gid, &d, &[magnet], &o).await {
                Ok(new) => wanted.gid = new,
                Err(CallError::Rejected(e)) => { self.keep_as_before(before); return Err(plain_error(&e)) }
                Err(CallError::Uncertain(_)) => return Err(LOST.into()),
            }
        }
        self.torrents.copies.notify_one();
        Ok(wanted)
    }

    /// Pauses or resumes single files. With none left to fetch the whole download is paused, and it goes on with the first that is resumed.
    pub(super) async fn pause_files(&self, gid: &str, files: &[usize], paused: bool) -> Result<(), String> {
        self.pause_or_go_on(gid, files, paused).await.map(|_| ())
    }

    /// Gives the id of the download, another one when it had ended.
    pub(super) async fn pause_or_go_on(&self, gid: &str, files: &[usize], paused: bool) -> Result<String, String> {
        let _turn = self.torrents.turn.lock().await;
        let d = self.torrent_row(gid).await?;
        if !live(&d) {
            if paused {
                return Err("This download has ended".into());
            }
            let again = chosen(&d).iter().filter(|f| f.state != "complete" && files.contains(&f.index)).map(|f| Want { index: f.index, place: None, own: false }).collect::<Vec<_>>();
            return self.widen_ended(gid, &again, false).await.map(|w| w.gid);
        }
        if d["pathweftChoose"] == "true" {
            return Err("Choose its files first".into());
        }
        let open: Vec<usize> = chosen(&d).iter().filter(|f| f.state != "complete").map(|f| f.index).collect();
        let before = self.set_for(gid).await?.paused;
        let mut now = before.clone();
        let whole = d["status"] == "paused";
        if paused {
            now.extend(open.iter().filter(|n| files.contains(n)));
        } else {
            now.retain(|n| !files.contains(n));
            // All of it was paused: only what was named goes on.
            if whole {
                now.extend(open.iter().filter(|n| !files.contains(n)));
            }
        }
        if now != before {
            self.change_files(gid, json!({ PAUSED: list(now.iter().copied()) })).await.map_err(said)?;
        }
        if paused && d["status"] == "waiting" && open.iter().all(|n| now.contains(n)) {
            self.engine_does("aria2.pause", gid).await?;
        } else if !paused && whole && open.iter().any(|n| files.contains(n)) {
            self.engine_does("aria2.unpause", gid).await?;
        } else if !paused && chosen(&d).iter().any(|f| f.state == "error" && files.contains(&f.index)) {
            self.start_over(gid).await?;
        }
        let _ = self.rpc.save_session().await;
        Ok(gid.into())
    }

    /// The engine tries a file that failed again when its torrent starts, with all that it has.
    async fn start_over(&self, gid: &str) -> Result<(), String> {
        self.engine_does("aria2.pause", gid).await?;
        for _ in 0..300 {
            let d = self.torrent_row(gid).await?;
            if d["status"] == "paused" && d["stopping"] != "true" {
                break;
            }
            tokio::time::sleep(Duration::from_millis(100)).await;
        }
        self.engine_does("aria2.unpause", gid).await
    }

    /// Resume of a whole torrent leaves files alone that were paused singly. When there are no others, those are what is meant.
    pub(super) async fn resume_its_files(&self, gid: &str) -> Result<(), String> {
        let _turn = self.torrents.turn.lock().await;
        let d = self.torrent_row(gid).await?;
        let open: Vec<usize> = chosen(&d).iter().filter(|f| f.state != "complete").map(|f| f.index).collect();
        if d["pathweftChoose"] == "true" || open.is_empty() || !open.iter().all(|n| set_paused(&d, *n)) {
            return Ok(());
        }
        self.change_files(gid, json!({ PAUSED: "" })).await.map_err(said)
    }

    pub(super) async fn put_files_first(&self, gid: &str, files: &[usize], priority: &str) -> Result<(), String> {
        let _turn = self.torrents.turn.lock().await;
        let mut now = self.set_for(gid).await?.priority;
        for n in files {
            now.remove(n);
            if priority != "normal" {
                now.insert(*n, priority.into());
            }
        }
        self.change_files(gid, json!({ PRIORITY: as_lines(&now) })).await.map_err(said)?;
        let _ = self.rpc.save_session().await;
        Ok(())
    }

    /// Files that were let go after the end are not fetched when the torrent starts again.
    pub(super) fn without_gone(&self, gid: &str, d: &Value, options: &mut Map<String, Value>) {
        let gone = self.store().torrent(gid).map(|t| t.gone.clone()).unwrap_or_default();
        if gone.is_empty() {
            return;
        }
        let picked = d["files"].as_array().into_iter().flatten().filter(|f| f["selected"] == "true").map(|f| number(&f["index"]) as usize);
        let left: Vec<usize> = picked.filter(|n| !gone.contains(n)).collect();
        if !left.is_empty() {
            options.insert(SELECT.into(), json!(list(left)));
        }
    }

    /// Finished files off the list; the torrent goes on sharing by its own rules. The last one of an ended torrent takes its row along.
    pub(super) async fn clear_files(&self, gid: &str, files: &[usize]) -> Result<(), String> {
        let _turn = self.torrents.turn.lock().await;
        let d = self.torrent_row(gid).await?;
        let there = chosen(&d);
        if there.iter().any(|f| files.contains(&f.index) && f.state != "complete") {
            return Err("Only a finished file can be cleared".into());
        }
        self.keep_torrent(gid, hash(&d), |t| t.cleared.extend(there.iter().map(|f| f.index).filter(|n| files.contains(n))))?;
        if !live(&d) && self.store().torrent(gid).is_some_and(|t| there.iter().all(|f| t.hides(f.index))) {
            self.take_away(gid, None).await?;
            self.keep_torrent(gid, hash(&d), |t| (t.whole, t.listed, t.own, t.cleared, t.gone) = Default::default())?;
            let _ = self.rpc.save_session().await;
        }
        Ok(())
    }

    /// The download goes, also from the results.
    /// `proof`: whose the files are that are deleted then, asked once more after the last write, before the engine forgets them (#996).
    async fn take_away(&self, gid: &str, mut proof: Option<&mut evidence::Evidence>) -> Result<(), String> {
        let _reservation = self.reserve_replacement(gid).ok_or("It is being added again this moment; try again")?;
        if self.rpc.remove_download_result(gid).await.is_ok() {
            return Ok(());
        }
        if let Err(e) = self.engine_does("aria2.remove", gid).await {
            // It may have ended by itself meanwhile.
            return self.rpc.remove_download_result(gid).await.map_err(|_| e);
        }
        // The engine takes a moment to stop it.
        for n in 0..50 {
            let ended = match &mut proof {
                Some(proof) if n < 49 => {
                    let ended = match self.rpc.call_checked("aria2.tellStatus", vec![json!(gid), json!(["status", "pathweftFiles"])]).await {
                        Ok(d) => !live(&d) && d["pathweftFiles"]["settled"] != false,
                        Err(CallError::Rejected(e)) if not_there(&e) => break,
                        Err(_) => false,
                    };
                    if ended {
                        **proof = self.evidence(gid).await;
                    }
                    ended
                }
                _ => true,
            };
            if ended && self.rpc.remove_download_result(gid).await.is_ok() {
                break;
            }
            tokio::time::sleep(Duration::from_millis(100)).await;
        }
        Ok(())
    }

    /// The owner chooses the files of a download anew. The caller has the turn, and tells the engine in it (#995). Gives what was his before.
    pub(super) fn choose_as_owner(&self, gid: &str, files: &BTreeSet<usize>) -> Result<Kept, String> {
        let before = self.keep_torrent(gid, "", |t| {
            (t.whole, t.listed, t.own) = (false, true, files.clone());
            t.cleared.retain(|n| !files.contains(n));
        })?;
        Ok(before.into_iter().find(|t| t.gid == gid).unwrap_or_default())
    }

    /// The engine did not take that choice.
    pub(super) fn not_chosen(&self, gid: &str, before: Kept) {
        let _ = self.keep_torrent(gid, "", |t| (t.whole, t.listed, t.own, t.cleared) = (before.whole, before.listed, before.own, before.cleared));
    }

    /// `pathweft.fileChange`: one change for several files, of any torrents. `remove` takes the id of a torrent too, for all of it (#1003); the
    /// answer then names what was `deleted`, what was `kept` with the reason, and in `files` what came of each file by its number.
    pub async fn file_change(&self, ids: &[String], action: &str, delete: bool, priority: &str) -> Result<Value, String> {
        if !matches!(action, "pause" | "resume" | "remove" | "clear" | "priority") {
            return Err("Unknown action".into());
        }
        if action == "priority" && !matches!(priority, "high" | "normal" | "low") {
            return Err("The priority is high, normal or low".into());
        }
        let (mut torrents, mut errors, mut changed, mut moved) = (BTreeMap::<String, Vec<usize>>::new(), Map::new(), Vec::new(), Map::new());
        let mut whole = Vec::new();
        for id in ids {
            match FileId::parse(id) {
                None if action == "remove" && !id.is_empty() && !id.contains('#') => whole.push(id),
                Some(f) => torrents.entry(f.gid).or_default().push(f.index),
                None => { errors.insert(id.clone(), json!("This is no file of a torrent")); }
            }
        }
        for (gid, files) in torrents {
            // The list may still have the id from before.
            let now = self.store().moved.get(&gid).map_or_else(|| gid.clone(), |(to, _)| to.clone());
            let there: BTreeSet<usize> = match self.torrent_files(&now).await {
                Ok(there) => there.iter().map(|f| f.index).collect(),
                Err(e) => {
                    errors.extend(files.iter().map(|n| (format!("{gid}#{n}"), json!(e))));
                    continue;
                }
            };
            let (files, missing): (Vec<usize>, Vec<usize>) = files.into_iter().partition(|n| there.contains(n));
            errors.extend(missing.iter().map(|n| (format!("{gid}#{n}"), json!(GONE))));
            let done = match action {
                "pause" | "resume" => self.pause_or_go_on(&now, &files, action == "pause").await.map(|to| if to != gid { moved.insert(gid.clone(), json!(to)); }),
                "remove" => self.let_go_files(&now, &files, delete).await,
                "clear" => self.clear_files(&now, &files).await,
                _ => self.put_files_first(&now, &files, priority).await,
            };
            let ids = files.iter().map(|n| format!("{gid}#{n}"));
            match done {
                Ok(()) => changed.extend(ids),
                Err(e) => errors.extend(ids.map(|id| (id, json!(e)))),
            }
        }
        let (mut deleted, mut kept, mut each) = (Vec::new(), Vec::new(), Vec::new());
        for gid in &whole {
            let now = self.store().moved.get(*gid).map_or_else(|| gid.to_string(), |(to, _)| to.clone());
            match self.let_go_whole(&now, delete).await {
                Ok(gone) => {
                    changed.push(gid.to_string());
                    each.extend(gone.files.iter().map(|(number, (path, off))| {
                        let mut file = json!({ "number": number, "deleted": off, "path": path });
                        if let Some((_, why)) = gone.kept.iter().find(|(p, _)| !off && p == path) {
                            file["reason"] = json!(why);
                        }
                        file
                    }));
                    deleted.extend(gone.deleted);
                    kept.extend(gone.kept.into_iter().map(|(path, reason)| json!({ "path": path, "reason": reason })));
                }
                Err(e) => { errors.insert(gid.to_string(), json!(e)); }
            }
        }
        let mut told = json!({ "changed": changed, "errors": errors, "moved": moved });
        if !whole.is_empty() {
            (told["deleted"], told["kept"], told["files"]) = (json!(deleted), json!(kept), json!(each));
        }
        Ok(told)
    }
}

fn set_paused(d: &Value, index: usize) -> bool {
    d["pathweftFiles"]["selected"].as_array().into_iter().flatten().any(|f| number(&f["index"]) as usize == index && f["paused"] == true)
}
