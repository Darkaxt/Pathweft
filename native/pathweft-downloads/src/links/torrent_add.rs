//! A torrent on its way into the list (TORR-01, TORR-02, TORR-07): each file that was chosen with its own place, and one that is in the list
//! already joined.

use super::add::{Added, Plan};
use super::torrent_files::{PLACES, Want, chosen, places};
use super::{Links, key_of};
use crate::folders::resolve_dir;
use crate::resolver::{Found, Kind, magnet_hash, text};
use crate::rpc_client::CallError;
use aria2_protocol::bittorrent::magnet::files_in_link;
use base64::Engine;
use serde_json::{Map, Value, json};
use std::path::{Path, PathBuf};

/// What came of an add, as the engine tells it: `added` and `present` count from 1, None while the files are not known.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Joined {
    pub gid: String,
    pub joined: bool,
    pub added: Option<Vec<usize>>,
    pub present: Option<Vec<usize>>,
}

impl Joined {
    fn of(v: &Value) -> Option<Self> {
        let numbers = |name: &str| v[name].as_array().map(|l| l.iter().filter_map(|n| n.as_u64().map(|n| n as usize)).collect());
        Some(Self { gid: v["gid"].as_str()?.into(), joined: v["joined"] == true, added: numbers("added"), present: numbers("present") })
    }
}

/// The path of a file inside its torrent, as the engine lays it out below the download's folder.
fn inside(f: &Found, path: &str) -> PathBuf {
    let parts = path.split(['/', '\\']).filter(|p| !p.is_empty()).map(text::safe_name);
    let set = f.name.as_deref().map(text::safe_name).filter(|_| f.files.len() > 1 || path.contains('/'));
    set.into_iter().chain(parts).collect()
}

impl Links {
    /// Each chosen file with its place: in the folder that was asked for, or in the one of its own type.
    fn wants(&self, plan: &Plan, f: &Found, picked: &[usize], out: Option<&str>) -> Vec<Want> {
        let settings = plan.settings.clone().unwrap_or_else(|| self.settings());
        let base = Path::new(&settings.dir);
        let files: Vec<_> = f.files.iter().filter(|l| picked.is_empty() || picked.contains(&l.index)).collect();
        let whole = self.place(plan, &settings, f);
        files.iter().map(|l| {
            let own = resolve_dir(base, &settings.folders, Some(&l.path), false);
            let dir = if plan.dir.is_some() || own == base { whole.clone() } else { self.place(&Plan { dir: Some(own), ..plan.clone() }, &settings, f) };
            let place = match out.filter(|_| files.len() == 1) {
                Some(name) => dir.join(name),
                None => dir.join(inside(f, &l.path)),
            };
            Want { index: l.index, place: Some(place), own: !plan.by_program }
        }).collect()
    }

    /// Adds a torrent or its magnet, or its files to the download that has it. `picked`: the chosen files, none for all.
    pub(super) async fn add_torrent(&self, f: &Found, mut o: Map<String, Value>, picked: &[usize], plan: &Plan) -> Result<Joined, CallError> {
        let _turn = self.torrents.turn.lock().await;
        let hash = magnet_hash(f).unwrap_or_default();
        let named = o.remove("out");
        let out = named.as_ref().and_then(Value::as_str).map(text::safe_name).filter(|n| !n.is_empty());
        let wants = self.wants(plan, f, picked, out.as_deref());
        let rows = self.all_held(&hash).await.map_err(CallError::Rejected)?;
        // The engine's own layout needs no list, which would be long for a torrent of thousands of files.
        let dir = PathBuf::from(o["dir"].as_str().unwrap_or(""));
        let usual = wants.iter().all(|w: &Want| f.files.iter().any(|l| l.index == w.index && w.place.as_ref().is_some_and(|p| key_of(&p.to_string_lossy()) == key_of(&dir.join(inside(f, &l.path)).to_string_lossy()))));
        if !rows.is_empty() || !usual {
            o.insert(PLACES.into(), json!(places(wants.iter())));
        } else if let Some(name) = named.filter(|_| wants.is_empty()) {
            o.insert("out".into(), name);
        }
        // Of several that an earlier version left (TORR-11) the engine picks one: which files that has is known with its answer.
        let there = if let [only] = rows.as_slice() { Some(only) } else { None };
        let gid = there.and_then(|d| d["gid"].as_str()).unwrap_or("");
        let files = there.map(chosen).unwrap_or_default();
        // The files that a magnet names (`so=`) are his, not all of them. Their places are the engine's: no list is known yet.
        let named = if f.kind == Kind::Magnet && picked.is_empty() { files_in_link(&f.url).unwrap_or_default() } else { Vec::new() };
        let named: Vec<Want> = named.into_iter().map(|index| Want { index, place: None, own: !plan.by_program }).collect();
        let whole = !plan.by_program && picked.is_empty() && named.is_empty();
        let before = self.keep_torrent(gid, &hash, |t| {
            t.want(&wants, &files);
            t.want(&named, &files);
            t.whole |= whole;
            if whole {
                t.own.clear();
            }
        }).map_err(CallError::Rejected)?;
        let added = match self.ask(f, &o).await {
            Ok(added) => added,
            Err(e) => {
                // One that may have arrived finds what was kept by its hash.
                if matches!(e, CallError::Rejected(_)) {
                    self.keep_as_before(before);
                }
                return Err(e);
            }
        };
        // Its id, and the places of a download that came between the look and the add.
        let row = if added.joined { self.held_as(&added.gid).await } else { None };
        let hash = row.as_ref().and_then(|d| d["infoHash"].as_str()).unwrap_or(&hash).to_string();
        let files = row.as_ref().map(chosen).unwrap_or_default();
        let present = added.present.clone().unwrap_or_default();
        let there: Vec<Want> = wants.into_iter().filter(|w| present.contains(&w.index)).collect();
        let _ = self.keep_torrent(&added.gid, &hash, |t| t.want(&there, &files));
        self.torrents.copies.notify_one();
        Ok(added)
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
        Ok(self.all_held(hash).await?.into_iter().next())
    }

    async fn all_held(&self, hash: &str) -> Result<Vec<Value>, String> {
        if hash.is_empty() {
            return Ok(Vec::new());
        }
        let mut all = self.everything().await.map_err(|_| "The engine did not answer")?;
        all.retain(|d| matches!(d["status"].as_str(), Some("active" | "waiting" | "paused")) && d["infoHash"].as_str().is_some_and(|h| h.eq_ignore_ascii_case(hash)));
        Ok(all)
    }

    async fn held_as(&self, gid: &str) -> Option<Value> {
        self.rpc.tell_status_of(gid, &["gid", "status", "infoHash", "bittorrent", "pathweftFiles"]).await.ok()
    }
}
