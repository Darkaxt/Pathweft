//! A torrent on its way into the list (TORR-01, TORR-02, TORR-07): each file that was chosen with its own place, and one that is in the list
//! already joined.

use super::add::{Added, Plan};
use super::torrent_files::{Kept, LOST, PLACES, SELECT, TorrentFile, Want, as_lines, by_file, chosen, hash as hash_of, list, listed, places, stands_for};
use super::{Links, key_of};
use crate::folders::resolve_dir;
use crate::resolver::{Found, Kind, LinkFile, magnet_hash, text};
use crate::rpc_client::CallError;
use crate::settings::Settings;
use aria2_protocol::bittorrent::magnet::{MagnetLink, files_in_link};
use base64::Engine;
use serde::{Deserialize, Serialize};
use serde_json::{Map, Value, json};
use std::collections::{BTreeMap, BTreeSet};
use std::path::{Path, PathBuf};

/// What came of an add, as the engine tells it: `added` and `present` count from 1, None while the files are not known.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Joined {
    pub gid: String,
    pub joined: bool,
    pub added: Option<Vec<usize>>,
    pub present: Option<Vec<usize>>,
    /// The id that the download had before, when it has another one now.
    pub replaced: Option<String>,
}

impl Joined {
    fn of(v: &Value) -> Option<Self> {
        let numbers = |name: &str| v[name].as_array().map(|l| l.iter().filter_map(|n| n.as_u64().map(|n| n as usize)).collect());
        Some(Self { gid: v["gid"].as_str()?.into(), joined: v["joined"] == true, added: numbers("added"), present: numbers("present"), replaced: v["replaced"].as_str().map(str::to_string) })
    }
}

/// The path of a file inside its torrent, as the engine lays it out below the download's folder.
fn inside(f: &Found, path: &str) -> PathBuf {
    let parts = path.split(['/', '\\']).filter(|p| !p.is_empty()).map(text::safe_name);
    let set = f.name.as_deref().map(text::safe_name).filter(|_| f.files.len() > 1 || path.contains('/'));
    set.into_iter().chain(parts).collect()
}

/// An add whose files have no names yet: where they go once they are known.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub(super) struct Request {
    folder: PathBuf,
    /// The folder goes by the type of each file: what comes below that one.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    below: Option<PathBuf>,
    /// None for all.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    files: Vec<usize>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    name: Option<String>,
    own: bool,
    /// The files of the download that it came to, none of them for all: they lie where that one wants them, also when its own request is done.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    beside: Option<Vec<usize>>,
}

impl Request {
    /// Another request has the file at its place: this one gets a copy.
    fn copies(&self, index: usize) -> bool {
        self.beside.as_ref().is_some_and(|b| b.is_empty() || b.contains(&index))
    }

    /// Each chosen file with its place: in the folder that was asked for, or in the one of its own type.
    fn wants(&self, settings: &Settings, f: &Found) -> Vec<Want> {
        let base = Path::new(&settings.dir);
        let files: Vec<_> = f.files.iter().filter(|l| self.files.is_empty() || self.files.contains(&l.index)).collect();
        files.iter().map(|l| {
            let own = self.below.as_ref().map(|below| (resolve_dir(base, &settings.folders, Some(&l.path), false), below)).filter(|(own, _)| own != base);
            let dir = own.map_or_else(|| self.folder.clone(), |(own, below)| own.join(below));
            let place = match self.name.as_ref().filter(|_| files.len() == 1) {
                Some(name) => dir.join(name),
                None => dir.join(inside(f, &l.path)),
            };
            Want { index: l.index, place: Some(place), own: self.own }
        }).collect()
    }
}

/// The same for a download whose request is not kept, as an earlier version left it: `at` are the places it has by number.
fn requests_in(options: &Map<String, Value>, at: &BTreeMap<usize, String>, own: bool) -> Vec<Request> {
    let text = |name: &str| options.get(name).and_then(Value::as_str).unwrap_or("");
    let select = listed(text(SELECT));
    let numbered = at.iter().filter(|(n, _)| select.is_empty() || select.contains(n));
    let mut all: Vec<Request> = numbered.filter_map(|(n, place)| {
        let place = Path::new(place);
        Some(Request { folder: place.parent()?.into(), files: vec![*n], name: Some(place.file_name()?.to_str()?.into()), own, ..Default::default() })
    }).collect();
    let rest: Vec<usize> = select.iter().copied().filter(|n| !at.contains_key(n)).collect();
    if select.is_empty() || !rest.is_empty() {
        all.push(Request { folder: text("dir").into(), files: rest, name: Some(text("out").to_string()).filter(|n| !n.is_empty()), own, ..Default::default() });
    }
    all
}

/// What an add wants, for what is kept of its torrent.
struct New {
    wants: Vec<Want>,
    /// By their numbers, while they have no names.
    unnamed: Vec<Want>,
    request: Option<Request>,
    whole: bool,
}

impl New {
    fn keep(&self, t: &mut Kept, files: &[TorrentFile]) {
        t.want(&self.wants, files);
        t.want(&self.unnamed, files);
        if self.whole {
            t.whole = true;
            t.own.clear();
        }
        self.request.iter().for_each(|r| t.ask(r.clone()));
    }
}

fn id(d: &Value) -> String {
    d["gid"].as_str().unwrap_or("").to_string()
}

/// A magnet that failed before its description came has its hash in its address only.
pub(super) fn hash_in(d: &Value) -> String {
    if let Some(has) = d["infoHash"].as_str().filter(|h| !h.is_empty()) {
        return has.into();
    }
    let mut uris = [&d["pathweftFiles"]["first"]["uris"], &d["files"][0]["uris"]].into_iter().filter_map(Value::as_array).flatten();
    uris.find_map(|u| MagnetLink::parse(u["uri"].as_str()?).ok()).map(|m| m.info_hash_hex()).unwrap_or_default()
}

fn of_torrent(d: &Value, hash: &str) -> bool {
    hash_in(d).eq_ignore_ascii_case(hash)
}

pub(super) fn same_place(a: &Path, b: &Path) -> bool {
    key_of(&a.to_string_lossy()) == key_of(&b.to_string_lossy())
}

fn live(d: &Value) -> bool {
    matches!(d["status"].as_str(), Some("active" | "waiting" | "paused"))
}

impl Links {
    fn request(&self, plan: &Plan, settings: &Settings, f: &Found, picked: Vec<usize>, name: Option<String>) -> Request {
        let below = plan.dir.is_none().then(|| self.place(&Plan { dir: Some(PathBuf::new()), ..plan.clone() }, settings, f));
        Request { folder: self.place(plan, settings, f), below, files: picked, name, own: !plan.by_program, beside: None }
    }

    /// The files of a torrent in the list by their names in it; none while its description is not there.
    async fn named(&self, gid: &str) -> Option<Found> {
        let d = self.rpc.tell_status(gid).await.ok()?;
        let set = d["bittorrent"]["info"]["name"].as_str().filter(|n| !n.is_empty())?;
        let dir = PathBuf::from(d["dir"].as_str().unwrap_or(""));
        let told = chosen(&d);
        let files: Vec<LinkFile> = d["files"].as_array()?.iter().filter_map(|f| {
            let index = f["index"].as_str()?.parse().ok()?;
            // One that lies at a place of its own is known by its number only.
            if let Some(t) = told.iter().find(|t| t.index == index && !t.name.is_empty()) {
                return Some(LinkFile { index, path: t.name.replace('\\', "/"), size: t.length });
            }
            let path = PathBuf::from(f["path"].as_str()?);
            let path = path.strip_prefix(&dir).unwrap_or(&path);
            // One of several is in a folder of the torrent's name.
            let path = path.strip_prefix(text::safe_name(set)).ok().filter(|p| !p.as_os_str().is_empty()).unwrap_or(path);
            Some(LinkFile { index, path: path.to_string_lossy().replace('\\', "/"), size: 0 })
        }).collect();
        let mut f = Found::default();
        (f.name, f.files) = (Some(set.into()), files);
        Some(f).filter(|f| !f.files.is_empty())
    }

    /// What the failed download `gid` wants, whose description never came, when it joins `there`. When that one has no names either, nothing
    /// yet: both requests are kept until the names are known, the one of `there` first, so that its files stay where they are.
    pub(super) async fn wanted_unnamed(&self, gid: &str, there: &Value, options: &Map<String, Value>, at: &BTreeMap<usize, String>) -> Result<Vec<Want>, String> {
        if options.get("pause-metadata").is_some_and(|p| p == "true") {
            return Ok(Vec::new());
        }
        let to = id(there);
        let (mut mine, asked) = {
            let s = self.store();
            (s.torrent(gid).map(|t| t.requests.clone()).unwrap_or_default(), s.torrent(&to).is_some_and(|t| !t.requests.is_empty()))
        };
        let programs = self.programs.has_download(gid);
        if mine.is_empty() && (!programs || self.programs.is_shared(gid)) {
            mine = requests_in(options, at, true);
        }
        if programs {
            // They choose theirs themselves once the names are known.
            mine.retain(|r| r.own);
            self.keep_torrent(gid, "", |t| t.requests.clone_from(&mine))?;
            if mine.is_empty() {
                return Ok(Vec::new());
            }
        }
        if there["bittorrent"]["info"].is_object() {
            let f = self.named(&to).await.ok_or("The engine did not answer")?;
            let mut wants: Vec<Want> = Vec::new();
            for w in mine.iter().flat_map(|r| r.wants(&self.settings(), &f)) {
                // A place given by number comes before the folder.
                if !(at.contains_key(&w.index) && wants.iter().any(|has| has.index == w.index)) {
                    wants.push(w);
                }
            }
            return Ok(wants);
        }
        if !asked && there["pathweftChoose"] != "true" {
            let options: Map<String, Value> = self.rpc.get_option(&to).await.map_err(|_| "The engine did not answer")?.into_iter().collect();
            let theirs = requests_in(&options, &by_file(options.get(PLACES).and_then(Value::as_str).unwrap_or("")), !self.programs.has_download(&to));
            self.keep_torrent(&to, &hash_in(there), |t| theirs.into_iter().for_each(|r| t.ask(r)))?;
        }
        let beside = self.asked_for(&to);
        mine.iter_mut().for_each(|r| r.beside.clone_from(&beside));
        self.keep_torrent(gid, &hash_in(there), |t| t.requests = mine)?;
        Ok(Vec::new())
    }

    /// The numbers of the files that are asked for without names, none of them for all. None: nothing is.
    pub(super) fn asked_for(&self, gid: &str) -> Option<Vec<usize>> {
        let s = self.store();
        let requests = &s.torrent(gid).filter(|t| !t.requests.is_empty())?.requests;
        Some(if requests.iter().any(|r| r.files.is_empty()) { Vec::new() } else { requests.iter().flat_map(|r| r.files.iter().copied()).collect::<BTreeSet<_>>().into_iter().collect() })
    }

    /// Adds a torrent or its magnet, or its files to the download that has it. `picked`: the chosen files, none for all.
    pub(super) async fn add_torrent(&self, f: &Found, mut o: Map<String, Value>, picked: &[usize], plan: &Plan) -> Result<Joined, CallError> {
        let _turn = self.torrents.turn.lock().await;
        let hash = magnet_hash(f).unwrap_or_default();
        let named = o.remove("out");
        let out = named.as_ref().and_then(Value::as_str).map(text::safe_name).filter(|n| !n.is_empty());
        let settings = plan.settings.clone().unwrap_or_else(|| self.settings());
        let (rows, ended, failed) = self.rows_of_torrent(&hash).await.map_err(CallError::Rejected)?;
        // What he picked counts, else the files that the magnet itself names (`so=`).
        let picked = if picked.is_empty() && f.kind == Kind::Magnet { files_in_link(&f.url).unwrap_or_default() } else { picked.to_vec() };
        let whole = picked.is_empty();
        let request = self.request(plan, &settings, f, picked, out);
        let known = match rows.first().or(ended.as_ref()) {
            Some(d) if f.files.is_empty() => self.named(&id(d)).await,
            _ => None,
        };
        let wants = request.wants(&settings, known.as_ref().unwrap_or(f));
        let waits_for_choice = plan.choose && whole;
        if let Some(gid) = ended.as_ref().map(id).filter(|_| rows.is_empty() && !wants.is_empty() && !waits_for_choice) {
            return self.join_ended(&gid, &hash, &wants, whole && !plan.by_program, o.get("pause").is_some_and(|p| p == "true")).await;
        }
        // The engine's own layout needs no list, which would be long for a torrent of thousands of files.
        let dir = PathBuf::from(o["dir"].as_str().unwrap_or(""));
        let usual = wants.iter().all(|w: &Want| f.files.iter().any(|l| l.index == w.index && w.place.as_ref().is_some_and(|p| same_place(p, &dir.join(inside(f, &l.path))))));
        if !rows.is_empty() || !usual {
            o.insert(PLACES.into(), json!(places(wants.iter())));
        } else if let Some(name) = named.filter(|_| wants.is_empty()) {
            o.insert("out".into(), name);
        }
        // Of several that an earlier version left (TORR-11) the engine picks one: which files that has is known with its answer.
        let there = if let [only] = rows.as_slice() { Some(only) } else { None };
        let gid = there.map(id).unwrap_or_default();
        let files = there.map(chosen).unwrap_or_default();
        // Files without a name yet are his by their numbers.
        let unnamed: Vec<Want> = if wants.is_empty() { request.files.iter().map(|n| Want { index: *n, place: None, own: request.own }).collect() } else { Vec::new() };
        let new = New { request: (wants.is_empty() && !waits_for_choice).then_some(request), wants, unnamed, whole: whole && !plan.by_program };
        let before = self.keep_torrent(&gid, &hash, |t| new.keep(t, &files)).map_err(CallError::Rejected)?;
        // One that failed before its description came goes on in the new one, with what it was to fetch.
        let failed = failed.as_ref().map(id).filter(|_| rows.is_empty() && ended.is_none());
        if let Some(old) = &failed {
            match self.select_with(old, &new).await.map_err(CallError::Rejected)? {
                Some(select) => o.insert(SELECT.into(), json!(select)),
                None => o.remove(SELECT),
            };
        }
        let added = match self.ask(f, &o).await {
            Ok(mut added) => {
                if let Some(old) = failed.filter(|old| *old != added.gid) {
                    (added.joined, added.replaced) = (true, Some(old));
                } else if !added.joined && !gid.is_empty() && gid != added.gid && added.replaced.is_none() {
                    // It was still there when it was looked for, and failed or finished before the engine had this one.
                    let select = self.select_with(&gid, &new).await.ok().flatten().unwrap_or_default();
                    let _ = self.rpc.call_checked("aria2.changeOption", vec![json!(added.gid), json!({ SELECT: select })]).await;
                    (added.joined, added.replaced) = (true, Some(gid.clone()));
                }
                added
            }
            Err(e) => {
                // One that may have arrived finds what was kept by its hash.
                if matches!(e, CallError::Rejected(_)) {
                    self.keep_as_before(before);
                }
                return Err(e);
            }
        };
        if let Some(old) = added.replaced.as_ref().filter(|old| **old != added.gid) {
            let mut s = self.store();
            let _ = self.change_id(&mut s, old, &added.gid, |s| { s.torrent_goes_on(old, &added.gid); Ok(()) });
        }
        if let Some(old) = &added.replaced {
            let _ = self.rpc.remove_download_result(old).await; // the engine may have done it
        }
        // The engine took another one than the one that was there a moment ago.
        if !gid.is_empty() && gid != added.gid && added.replaced.as_ref() != Some(&gid) {
            self.keep_as_before(before);
            let _ = self.keep_torrent(&added.gid, &hash, |t| new.keep(t, &[]));
        }
        // Its id, and the places of a download that came between the look and the add.
        let row = if added.joined { self.held_as(&added.gid).await } else { None };
        let hash = row.as_ref().and_then(|d| d["infoHash"].as_str()).unwrap_or(&hash).to_string();
        self.settle_kept(|s| s.adopt(&added.gid, &hash));
        let files = row.as_ref().map(chosen).unwrap_or_default();
        let present = added.present.clone().unwrap_or_default();
        let there: Vec<Want> = new.wants.iter().filter(|w| present.contains(&w.index)).cloned().collect();
        let _ = self.keep_torrent(&added.gid, &hash, |t| {
            t.want(&there, &files);
            t.show(new.wants.iter().chain(&new.unnamed).map(|w| w.index));
        });
        self.place_files_now(&added.gid).await;
        self.torrents.copies.notify_one();
        Ok(added)
    }

    /// The choice of a download together with a new one; None for all files.
    async fn select_with(&self, old: &str, new: &New) -> Result<Option<String>, String> {
        let options = self.rpc.get_option(old).await?;
        let mut select = listed(options.get(SELECT).and_then(Value::as_str).unwrap_or(""));
        let more: Vec<usize> = new.wants.iter().chain(&new.unnamed).map(|w| w.index).collect();
        if select.is_empty() || more.is_empty() {
            return Ok(None);
        }
        select.extend(more);
        Ok(Some(list(select)))
    }

    /// The torrent is in the list and has ended: that download has the new files too then (TORR-12).
    async fn join_ended(&self, gid: &str, hash: &str, wants: &[Want], whole: bool, paused: bool) -> Result<Joined, CallError> {
        let wanted = self.widen_ended(gid, wants, paused).await.map_err(|e| if e == LOST { CallError::Uncertain(e) } else { CallError::Rejected(e) })?;
        if whole {
            let _ = self.keep_torrent(&wanted.gid, hash, |t| t.whole = true);
        }
        let replaced = Some(gid.to_string()).filter(|old| *old != wanted.gid);
        Ok(Joined { gid: wanted.gid, joined: true, added: Some(wanted.added), present: Some(wanted.present), replaced })
    }

    /// The names of the files are known: what was asked for before that gets its places.
    pub(super) async fn place_files(&self, gid: &str) {
        let _turn = self.torrents.turn.lock().await;
        self.place_files_now(gid).await;
    }

    /// The caller has the turn. The first request for a file says where the engine puts it, each other place is a copy.
    pub(super) async fn place_files_now(&self, gid: &str) {
        let Some(requests) = self.store().torrent(gid).map(|t| t.requests.clone()).filter(|r| !r.is_empty()) else { return };
        let Some(d) = self.held_as(gid).await.filter(|d| d["pathweftChoose"] != "true") else { return };
        let Some(f) = self.named(gid).await else { return };
        let Ok(options) = self.rpc.get_option(gid).await else { return };
        let mut set = by_file(options.get(PLACES).and_then(Value::as_str).unwrap_or(""));
        let settings = self.settings();
        let was = chosen(&d);
        let mut there = was.clone();
        let (mut placed, mut moves) = (set.keys().copied().collect::<BTreeSet<usize>>(), false);
        let all = requests.iter().flat_map(|r| r.wants(&settings, &f).into_iter().map(|w| (r.copies(w.index), w)));
        let (copies, wants): (Vec<bool>, Vec<Want>) = all.filter(|(_, w)| was.iter().any(|t| t.index == w.index)).unzip();
        for (w, copy) in wants.iter().zip(copies) {
            let (Some(file), Some(place)) = (there.iter_mut().find(|t| t.index == w.index), &w.place) else { continue };
            if !copy && placed.insert(w.index) && live(&d) && file.state != "complete" && !stands_for(&file.place, place) {
                file.place.clone_from(place);
                set.insert(w.index, place.to_string_lossy().into_owned());
                moves = true;
            }
        }
        if moves {
            match self.rpc.call_checked("aria2.changeOption", vec![json!(gid), json!({ PLACES: as_lines(&set) })]).await {
                Ok(_) => {}
                // It is where it was, then, and is copied to all places that were asked for.
                Err(CallError::Rejected(e)) => { tracing::warn!("The files of a torrent stay in its folder: {e}"); there = was }
                Err(CallError::Uncertain(_)) => return, // it is looked at again at the next start
            }
        }
        let _ = self.keep_torrent(gid, hash_of(&d), |t| {
            t.requests.retain(|r| !requests.contains(r));
            t.want(&wants, &there);
        });
        self.torrents.copies.notify_one();
    }

    /// Whose the download is that has the torrent now: the owner's too once he adds it, and a program is told that it is his. Gives its id.
    pub(super) fn note_joined(&self, a: Joined, numbers: &[usize], plan: &Plan, out: &mut Added) -> String {
        let gid = a.gid.clone();
        if a.joined && !plan.by_program {
            self.programs.share(&gid);
        } else if a.joined && !self.programs.knows(&gid) {
            out.joined.extend(numbers);
        }
        out.torrents.push(a);
        gid
    }

    /// A lost answer is asked for once more: what arrived is joined then.
    async fn ask(&self, f: &Found, o: &Map<String, Value>) -> Result<Joined, CallError> {
        let mut again = true;
        loop {
            let answer = match &f.kind {
                Kind::Torrent(b) => self.rpc.call_checked("pathweft.addTorrent", vec![json!(base64::engine::general_purpose::STANDARD.encode(b)), json!([]), Value::Object(o.clone())]).await,
                _ => self.rpc.add_uri_told(std::slice::from_ref(&f.url), o).await,
            };
            match answer {
                Ok(v) => return Joined::of(&v).ok_or_else(|| CallError::Uncertain("The engine returned no id".into())),
                Err(e) if !again || matches!(&e, CallError::Rejected(m) if !m.contains("is just finished")) => return Err(e),
                Err(_) => again = false,
            }
            tokio::time::sleep(std::time::Duration::from_millis(500)).await;
        }
    }

    /// The download in the engine's list that has this torrent and has not ended.
    pub(super) async fn held(&self, hash: &str) -> Result<Option<Value>, String> {
        Ok(self.rows_of_torrent(hash).await?.0.into_iter().next())
    }

    /// The downloads of this torrent that have not ended, the last one with files that has, and the last that failed before it had any.
    pub(super) async fn rows_of_torrent(&self, hash: &str) -> Result<(Vec<Value>, Option<Value>, Option<Value>), String> {
        if hash.is_empty() {
            return Ok(Default::default());
        }
        let mut all = self.everything().await.map_err(|_| "The engine did not answer")?;
        all.retain(|d| of_torrent(d, hash));
        let (rows, ended): (Vec<Value>, Vec<Value>) = all.into_iter().partition(live);
        let s = self.store();
        // One that goes on under another id already is on its way out of the list.
        let ended = ended.into_iter().filter(|d| matches!(d["status"].as_str(), Some("complete" | "error")) && !s.replaced.contains(d["gid"].as_str().unwrap_or("")));
        // One without its description has a stand-in for its files.
        let (mut files, mut none): (Vec<Value>, Vec<Value>) = ended.partition(|d| d["bittorrent"]["info"]["name"].is_string() && chosen(d).iter().any(|f| f.length > 0 && !f.place.to_string_lossy().contains("[METADATA]")));
        none.retain(|d| d["status"] == "error");
        Ok((rows, files.pop(), none.pop()))
    }

    async fn held_as(&self, gid: &str) -> Option<Value> {
        self.rpc.tell_status_of(gid, &["gid", "status", "infoHash", "bittorrent", "pathweftFiles"]).await.ok()
    }
}
