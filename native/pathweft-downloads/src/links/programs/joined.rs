//! A torrent of a submission that is in the list already (docs/DOWNLOADS-TORRENTS.md, TORR-01, TORR-08). The engine lets it join that download and
//! drops the mark of the submission, so the download is known by its info hash, which is written down before the engine is asked.

use super::lists::{Hand, Part};
use super::routes::named;
use super::waiting::described;
use super::*;
use crate::links::finished::FINISHED_KEYS;
use crate::links::torrent_files::{TorrentFile, chosen, list};
use crate::resolver::text::safe_name;
use aria2_protocol::bittorrent::magnet::{MagnetLink, files_in_link};
use aria2_protocol::bittorrent::torrent::parser::TorrentMeta;

/// All about one download, also its files.
const ROW: &[&str] = &["gid", "status", "totalLength", "completedLength", "dir", "errorMessage", "infoHash", "bittorrent", "belongsTo", "pathweftMark", "pathweftChoose", "pathweftFiles", "files"];
const NOT_THERE: &str = "Its torrent is in the list already, but this file was not found in it";
const JOINING: &str = "A link list of the owner is just joining this download; try again";
pub(super) const NONE_OF_THEM: &str = "The torrent has none of the files that were asked for";

/// The info hashes a torrent or a magnet can have in the engine's list.
fn hashes(f: &Found) -> Vec<String> {
    let mut all = match &f.kind {
        Kind::Magnet => MagnetLink::parse(&f.url).map(|m| vec![m.info_hash_hex(), m.info_hash_v2_hex().unwrap_or_default()]).unwrap_or_default(),
        Kind::Torrent(b) => TorrentMeta::parse(b).map(|m| vec![m.info_hash.as_hex(), hex::encode(m.network_info_hash()), m.info_hash_v2.map(hex::encode).unwrap_or_default()]).unwrap_or_default(),
        _ => Vec::new(),
    };
    all.retain(|h| !h.is_empty());
    all.iter_mut().for_each(|h| h.make_ascii_lowercase());
    all.dedup();
    all
}

/// The folder of a torrent of several files.
pub(super) fn root_of(d: &Value) -> Option<String> {
    let several = d["bittorrent"]["mode"] == "multi" || d["bittorrent"]["mode"].is_null() && d["pathweftFiles"]["count"].as_u64().is_some_and(|n| n > 1);
    d["bittorrent"]["info"]["name"].as_str().filter(|n| several && !n.is_empty()).map(str::to_string)
}

/// Where a file of a torrent lies in this folder: where the engine puts it by itself.
fn place(dir: &str, root: Option<&str>, name: &str) -> String {
    let mut at = PathBuf::from(dir);
    at.extend(root.map(safe_name));
    at.extend(name.split('/').filter(|p| !p.is_empty()).map(safe_name));
    at.to_string_lossy().replace('/', "\\")
}

/// `pathweft-file-places` for the chosen files of a torrent.
fn places(bytes: &[u8], dir: &Path, chosen: &[usize]) -> Option<String> {
    let m = TorrentMeta::parse(bytes).ok()?;
    let files = crate::resolver::opened::files_inside(bytes);
    let root = (files.len() > 1).then_some(m.info.name.as_str());
    let line = |n: &usize| files.iter().find(|f| f.index == *n).map(|f| format!("{n}={}", place(&dir.to_string_lossy(), root, &f.path)));
    Some(chosen.iter().filter_map(line).collect::<Vec<_>>().join("\n"))
}

fn hash_is(d: &Value, hashes: &[String]) -> bool {
    d["infoHash"].as_str().is_some_and(|h| hashes.iter().any(|k| k.eq_ignore_ascii_case(h)))
}

/// The magnet without the files it names.
pub(in crate::links) fn without_files(url: &str) -> String {
    match url.split_once('?') {
        Some((start, rest)) => format!("{start}?{}", rest.split('&').filter(|p| !p.get(..3).is_some_and(|n| n.eq_ignore_ascii_case("so="))).collect::<Vec<_>>().join("&")),
        None => url.into(),
    }
}

/// The files that a magnet names (BEP 53), numbered from 1; none when it means all of them.
pub(super) fn named_by(f: &Found) -> Vec<usize> {
    if f.kind == Kind::Magnet { files_in_link(&f.url).unwrap_or_default() } else { Vec::new() }
}

/// The same magnet with this choice, which wins over its own.
pub(in crate::links) fn with_files(url: &str, files: &[usize]) -> String {
    format!("{}&so={}", without_files(url), list(files.iter().filter(|n| **n > 0).map(|n| n - 1)))
}

impl Part {
    /// Where this link wants a file of a download that was there before; empty when the download is its own.
    pub(super) fn place(&self, root: Option<&str>, name: &str) -> String {
        if self.joined && !self.dir.is_empty() { place(&self.dir, root, name) } else { String::new() }
    }
}

impl Book {
    /// This part goes on in a download that was there before.
    fn join(&mut self, id: &str, part: usize, d: &Value) {
        let gid = d["gid"].as_str().unwrap_or_default();
        let of_it = |i: &&Item| gid_of(&i.id) == gid && i.state != State::Cancelled;
        // What no submission has is the owner's.
        let owners = !self.submissions.iter().filter(|s| s.id != id).flat_map(|s| &s.items).any(|i| of_it(&i) && !i.shared);
        let known = described(d) && d["bittorrent"].is_object();
        if known && d["pathweftChoose"] != "true" {
            self.wait_apart(gid, id);
        }
        let root = known.then(|| root_of(d)).flatten();
        let Some((p, items)) = self.part(id, part) else { return };
        (p.hand, p.joined, p.place_due) = (Hand::Done, true, true);
        for i in items {
            (i.id, i.state, i.shared, i.torbox, i.paused) = (gid.into(), State::Open, owners, Some(false), p.paused && i.file > 0);
            i.error.clear();
            if i.file > 0 && known {
                i.at = p.place(root.as_deref(), &i.name);
            }
        }
        self.number_files();
    }

    /// Others who still wait to choose from this download wait on, whatever it does now.
    pub(super) fn wait_apart(&mut self, gid: &str, but: &str) -> bool {
        let mut any = false;
        for s in self.submissions.iter_mut().filter(|s| s.id != but) {
            for i in s.items.iter().filter(|i| i.file == 0 && gid_of(&i.id) == gid && i.state != State::Cancelled) {
                if let Some(p) = s.parts.get_mut(i.part).filter(|p| p.choose && !p.joined) {
                    (p.joined, any) = (true, true);
                }
            }
        }
        any
    }

    fn due(&self) -> Vec<(String, usize)> {
        self.submissions.iter().flat_map(|s| s.parts.iter().enumerate().filter(|(_, p)| p.place_due).map(|(n, _)| (s.id.clone(), n))).collect()
    }

    /// The files of a choice as the download is asked for them, each at the place of the submission that chose.
    pub(super) fn wants(&self, c: &choices::Choice, by: &str) -> Vec<Want> {
        let Some(s) = self.submissions.iter().find(|s| s.id == by) else { return Vec::new() };
        let part = s.items.iter().find(|i| gid_of(&i.id) == c.gid).and_then(|i| s.parts.get(i.part));
        c.numbers().into_iter().map(|n| {
            let there = s.items.iter().find(|i| gid_of(&i.id) == c.gid && index_of(&i.id) == Some(n)).map(|i| i.at.clone());
            let new = || part.zip(c.name_of(by, n)).map(|(p, name)| p.place(c.root.as_deref(), name)).unwrap_or_default();
            let at = there.unwrap_or_else(new);
            Want { index: n, place: (!at.is_empty()).then(|| PathBuf::from(at)), own: false }
        }).collect()
    }

    /// Numbers that a link names and its torrent does not have.
    pub(super) fn no_such(&mut self, id: &str, part: usize, missing: &[usize]) {
        let Some(s) = self.submissions.iter_mut().find(|s| s.id == id) else { return };
        let Some(one) = s.items.iter().find(|i| i.part == part).cloned() else { return };
        let mut given = s.given();
        for n in missing {
            let none = Item { id: String::new(), file: *n, number: 0, name: String::new(), path: String::new(), at: String::new(), size: 0, done: 0, state: State::Failed, error: format!("The torrent has no file {n}"), ..one.clone() };
            s.put(None, none, &mut given);
        }
    }

    /// The files of a link list whose torrent joined another download. `had`: the files the list chose of it, each at its place.
    fn lead(&mut self, old: &str, new: &str, had: &[TorrentFile], files: &[(usize, String, u64)]) {
        let of_it = |i: &Item| gid_of(&i.id) == new && i.state != State::Cancelled;
        let has: Vec<String> = self.submissions.iter().filter(|s| s.items.iter().any(|i| of_it(i) && !i.shared)).map(|s| s.id.clone()).collect();
        for s in &mut self.submissions {
            // What no submission has is the owner's.
            let owners = has.iter().all(|id| *id == s.id);
            for i in s.items.iter_mut().filter(|i| gid_of(&i.id) == old && i.state == State::Open) {
                let own = i.place.replace('/', "\\").to_lowercase();
                let is = |name: &str| own.ends_with(&format!("\\{}", name.replace('/', "\\").to_lowercase()));
                let asked = Path::new(&i.place);
                let exact = had.iter().find(|f| files::same_place(&f.place.to_string_lossy(), &i.place));
                let at_place = exact.or_else(|| had.iter().find(|f| f.is_for(asked))).map(|f| f.index);
                // The longest name: a file of the same name can lie in a folder of the torrent.
                let by_name = || files.iter().filter(|(_, name, size)| is(name) && (i.size == 0 || *size == i.size)).max_by_key(|(_, name, _)| name.len()).map(|(n, ..)| *n);
                match index_of(&i.id).or(at_place).or_else(by_name) {
                    Some(n) => {
                        (i.id, i.at, i.shared) = (file_id(new, n), i.place.clone(), owners);
                        if let Some(p) = s.parts.get_mut(i.part) {
                            (p.joined, p.place_due) = (true, true);
                        }
                    }
                    None => (i.state, i.error) = (State::Failed, NOT_THERE.into()),
                }
            }
        }
    }
}

/// The ended row of a torrent in a link list of the owner that joined another download: its id, that one's, and what he wants there.
fn his_join(d: &Value) -> Option<(&str, &str, Vec<Want>)> {
    let (old, new) = (d["gid"].as_str()?, d["followedBy"][0].as_str()?);
    if d["status"] != "complete" || d["infoHash"].as_str().is_none_or(str::is_empty) || d["pathweftMark"].is_string() || d["belongsTo"].is_string() || old == new {
        return None;
    }
    let wants: Vec<Want> = chosen(d).into_iter().map(|f| Want { index: f.index, place: Some(f.place), own: true }).collect();
    (!wants.is_empty()).then_some((old, new, wants))
}

/// How a torrent or a magnet goes to the engine when a download of it is there.
pub(super) struct Joining {
    pub(super) url: String,
    pub(super) places: Option<String>,
    /// That download has ended.
    pub(super) ended: Option<String>,
}

impl Links {
    /// Writes down by what this link is found again. When its torrent is in the list, a magnet brings no files with it: they are chosen once
    /// their names are known, as only then each can go to its own place. An error: nothing may be added.
    pub(super) async fn before_the_add(&self, id: &str, part: usize, f: &Found, chosen: &[usize], dir: &Path, plan: &Plan) -> Result<Option<Joining>, String> {
        let hashes = hashes(f);
        if hashes.is_empty() {
            return Ok(None);
        }
        let there = self.everything().await?.iter().any(|d| hash_is(d, &hashes) && ["active", "waiting", "paused"].contains(&d["status"].as_str().unwrap_or("")));
        let mut ended = None;
        for hash in hashes.iter().filter(|_| !there) {
            ended = ended.or(self.rows_of_torrent(hash).await?.1);
        }
        let ended = ended.and_then(|d| d["gid"].as_str().map(str::to_string));
        let there = there || ended.is_some();
        drop(self.programs.commit(|b| {
            let Some((p, _)) = b.part(id, part) else { return false };
            (p.hashes, p.dir, p.wanted) = (hashes, dir.to_string_lossy().into_owned(), named_by(f));
            if there && f.kind == Kind::Magnet && !p.choose {
                (p.later, p.choose, p.names) = (true, true, true);
            }
            true
        })?);
        let places = match &f.kind {
            Kind::Torrent(b) if !chosen.is_empty() && !["out", "index-out"].iter().any(|o| plan.options.contains_key(*o)) => places(b, dir, chosen),
            _ => None,
        };
        Ok(there.then(|| Joining { url: without_files(&f.url), places, ended }))
    }

    /// The download that this link joined, by the engine's `answer` or by the info hash when that was lost. False: there is none.
    pub(super) async fn take_joined(&self, id: &str, part: usize, all: &[Value], answer: Option<&str>) -> bool {
        let asked = self.programs.book().part(id, part).filter(|(p, _)| p.hand == Hand::Asked).map(|(p, items)| {
            (p.hashes.clone(), items.iter().map(|i| i.file).filter(|n| *n > 0).chain(p.wanted.iter().copied()).collect::<Vec<_>>(), p.choose)
        });
        let Some((hashes, wanted, undecided)) = asked.filter(|(hashes, ..)| !hashes.is_empty()) else { return false };
        let replaced = self.store().replaced.clone();
        for d in all.iter().filter(|d| !d["belongsTo"].is_string() && d["status"] != "removed") {
            let Some(gid) = d["gid"].as_str().filter(|g| !replaced.contains(*g)) else { continue };
            if answer != Some(gid) && (!hash_is(d, &hashes) || !undecided && !self.has_chosen(d, gid, &wanted).await) {
                continue;
            }
            // Not written down, it is still on its way, and a later round looks again.
            let done = self.programs.commit(|b| {
                b.join(id, part, d);
                true
            }).is_ok();
            if done {
                self.after_the_join(id, part).await;
            }
            return true;
        }
        false
    }

    /// All of these files are chosen in the download, so the request has reached it. None: all there are.
    async fn has_chosen(&self, d: &Value, gid: &str, wanted: &[usize]) -> bool {
        if let Some(files) = d["pathweftFiles"]["selected"].as_array() {
            let there: HashSet<usize> = files.iter().filter_map(|f| f["index"].as_str()?.parse().ok()).collect();
            return if wanted.is_empty() { d["pathweftFiles"]["count"].as_u64() == Some(there.len() as u64) } else { wanted.iter().all(|n| there.contains(n)) };
        }
        match self.selected(gid).await {
            Ok(list) if d["pathweftChoose"] != "true" => list.is_empty() || !wanted.is_empty() && wanted.iter().all(|n| full::has_number(&list, *n)),
            _ => false,
        }
    }

    /// Tells the download the places of the files of this link, and what of them waits. What fails is done in a later round.
    async fn after_the_join(&self, id: &str, part: usize) {
        let (gid, wants, stop, first) = {
            let b = self.programs.book();
            let Some(s) = b.submissions.iter().find(|s| s.id == id) else { return };
            let Some(p) = s.parts.get(part) else { return };
            let of = || s.items.iter().filter(|i| i.part == part && matches!(i.state, State::Open | State::Failed) && waiting::in_engine(&i.id));
            let gid = of().next().map(|i| gid_of(&i.id).to_string()).unwrap_or_default();
            (gid, of().filter_map(|i| Some(i.want(index_of(&i.id)?))).collect::<Vec<Want>>(), p.paused, p.first)
        };
        if !wants.is_empty() {
            let numbers: Vec<usize> = wants.iter().map(|w| w.index).collect();
            let Ok(now) = self.want_files(&gid, &wants).await else { return };
            if self.run_or_stop(id, &now.gid, &numbers, stop).await.is_err() {
                return;
            }
        }
        if first && !gid.is_empty() {
            // One that runs has no place in the queue.
            let _ = self.rpc.change_position(&gid, 0, "POS_SET").await;
        }
        if self.rpc.save_session().await.is_err() {
            return;
        }
        drop(self.programs.commit(|b| b.part(id, part).map(|(p, _)| (p.place_due, p.first) = (false, false)).is_some()));
    }

    pub(super) async fn finish_joined(&self) {
        let due = self.programs.book().due();
        for (id, part) in due {
            self.after_the_join(&id, part).await;
        }
    }

    /// The description of a torrent is here that a magnet joined while it was searched for: its files are chosen now.
    pub(super) async fn choose_late(&self, id: &str, part: usize, gid: &str) {
        let Ok(row) = self.rpc.call("aria2.tellStatus", vec![json!(gid), json!(ROW)]).await else { return };
        let exact = self.programs.book().part(id, part).and_then(|(p, _)| p.torrent_select.clone());
        if let Some(exact) = exact {
            let Some(rows) = row["files"].as_array().filter(|rows| !rows.is_empty()) else { return };
            if row["pathweftFiles"]["count"].as_u64().is_some_and(|n| n != rows.len() as u64) {
                return;
            }
            let mut ids = HashSet::new();
            let files: Option<Vec<_>> = rows.iter().map(|f| {
                let index: usize = f["index"].as_str()?.parse().ok()?;
                if index == 0 || !ids.insert(index) { return None }
                Some((index, f["torrentPath"].as_str()?, f["length"].as_str()?.parse::<u64>().ok()?))
            }).collect();
            let Some(files) = files else { return };
            let matched = exact.find(files.into_iter().filter(|(_, path, _)| !crate::links::torbox::is_padding(path)));
            let number = match matched {
                Ok(n) => n,
                Err(why) => {
                    let _ = self.programs.commit(|b| {
                        b.refuse(id, part, why);
                        if let Some((p, _)) = b.part(id, part) { (p.names, p.selection_failed) = (false, true); }
                        true
                    }).is_ok();
                    return;
                }
            };
            let choice = {
                let mut b = self.programs.book();
                let Some((p, _)) = b.part(id, part) else { return };
                let start = !p.paused;
                b.choice(gid, &row, &[number], Some(id)).and_start(start)
            };
            let _ = self.choose(choice).await;
            return;
        }
        let there: Vec<usize> = named(&row).into_iter().map(|(n, ..)| n).collect();
        if there.is_empty() {
            return;
        }
        let (choice, missing) = {
            let mut b = self.programs.book();
            let Some((p, _)) = b.part(id, part) else { return };
            let (wanted, start) = (p.wanted.clone(), !p.paused);
            let (files, missing): (Vec<usize>, Vec<usize>) = if wanted.is_empty() { (there, Vec::new()) } else { wanted.into_iter().partition(|n| there.contains(n)) };
            if files.is_empty() {
                b.refuse(id, part, NONE_OF_THEM);
            }
            ((!files.is_empty()).then(|| b.choice(gid, &row, &files, Some(id)).and_start(start)), missing)
        };
        let Some(choice) = choice else {
            let _ = self.programs.save();
            return;
        };
        if self.choose(choice).await.is_ok() && !missing.is_empty() {
            let _ = self.programs.commit(|b| {
                b.no_such(id, part, &missing);
                true
            }).is_ok();
        }
    }

    /// Torrents of link lists that joined a download of the list: the engine ends their row and names that one. Their files go on there. Gives
    /// the rows that must not be read as finished.
    pub(super) async fn led_elsewhere(&self, rows: &[Value]) -> HashSet<String> {
        let ended: HashSet<String> = {
            let b = self.programs.book();
            let ids: HashSet<&str> = b.submissions.iter().flat_map(|s| &s.items).filter(|i| !i.place.is_empty() && i.at.is_empty() && i.state == State::Open).map(|i| gid_of(&i.id)).collect();
            rows.iter().filter(|d| d["status"] == "complete" && d["infoHash"].is_string()).filter_map(|d| d["gid"].as_str()).filter(|g| ids.contains(g)).map(str::to_string).collect()
        };
        let mut led = HashSet::new();
        for old in ended {
            let Ok(d) = self.rpc.call("aria2.tellStatus", vec![json!(old), json!(["gid", "status", "bittorrent", "pathweftFiles", "followedBy"])]).await else {
                led.insert(old); // it is asked again
                continue;
            };
            let Some(new) = d["followedBy"][0].as_str().filter(|new| *new != old) else { continue };
            led.insert(old.clone());
            let Ok(row) = self.rpc.call("aria2.tellStatus", vec![json!(new), json!(ROW)]).await else { continue };
            let files = named(&row);
            let done = !files.is_empty() && self.programs.commit(|b| {
                b.lead(&old, new, &chosen(&d), &files);
                true
            }).is_ok();
            if done {
                // One torrent has one row. Until its files were written down here this one was what they are found by.
                let _ = self.rpc.remove_download_result(&old).await;
                self.finish_joined().await;
            }
        }
        led
    }

    /// Of these files those that nobody but the submission `id` has at this moment. The caller has the torrents' turn: whoever asks for one
    /// writes that down under it.
    pub(in crate::links) async fn free_now(&self, id: &str, gid: &str, files: &[usize]) -> Result<Vec<usize>, String> {
        // Making them his needs the turn, so that is left to the next try.
        if self.rpc.tell_stopped_all_keys(FINISHED_KEYS).await?.iter().any(|d| his_join(d).is_some_and(|(_, to, _)| to == gid)) {
            return Err(JOINING.into());
        }
        let s = self.store();
        let b = self.programs.book();
        let his = |n: usize| s.torrent(gid).is_some_and(|t| t.owns(n));
        Ok(files.iter().copied().filter(|n| !his(*n) && !b.others(&files::file_id(gid, *n), id).0).collect())
    }

    /// Before a program pauses or lets go of files of this download: a link list of the owner may just have joined it, and what that chose
    /// is his (#966).
    pub(super) async fn his_lists(&self, gid: &str) -> Result<(), String> {
        for d in self.rpc.tell_stopped_all_keys(FINISHED_KEYS).await?.iter().filter(|d| d["followedBy"][0] == gid) {
            if !self.led_his(d).await {
                return Err(JOINING.into());
            }
        }
        Ok(())
    }

    /// The same for a link list of the owner, which no submission has: its files are his in the download that goes on. `d`: the ended row.
    /// False: it is to be tried again.
    pub(in crate::links) async fn led_his(&self, d: &Value) -> bool {
        let Some((old, new, wants)) = his_join(d) else { return true };
        if self.want_files(new, &wants).await.is_err() {
            return false;
        }
        self.programs.share(new);
        self.store().note_moved(old, new);
        self.rpc.remove_download_result(old).await.is_ok()
    }
}
