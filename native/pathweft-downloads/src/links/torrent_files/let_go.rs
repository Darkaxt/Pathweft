//! Files that leave a torrent, and with them the disk when nothing writes to them any more and nobody else has them.

use super::evidence::{Evidence, Stamp, UNPROVEN, delete_only};
use super::*;
use crate::links::Work;
use crate::links::torbox::hash_of;
use crate::links::torrent_add::same_place;
use aria2_core::filesystem::control_file::ControlFile;
use std::sync::atomic::Ordering::SeqCst;
use tokio::sync::MutexGuard;

/// A write that takes longer is not waited for: a drive that sleeps is back by then, one that was unplugged never is.
const LAST_WRITE: Duration = Duration::from_secs(30);
const UNREAD: &str = "the engine did not say whether it was chosen again";
const SHARED: &str = "another download has it";
const GOES_ON: &str = "another download of the same torrent can go on from it";

/// What became of files that leave with their data.
#[derive(Default)]
pub(in crate::links) struct Gone {
    /// Chosen again meanwhile; they stay.
    again: Vec<usize>,
    pub deleted: Vec<PathBuf>,
    /// Still on the disk, with the reason.
    pub kept: Vec<(PathBuf, String)>,
    /// Of each file of the torrent by its number: where it was, and whether it is off the disk (#1011).
    pub files: BTreeMap<usize, (PathBuf, bool)>,
}

impl Gone {
    fn stay(&mut self, files: &[&TorrentFile], why: &str) {
        files.iter().for_each(|f| self.stays(f.index, &f.place, why));
    }

    fn stays(&mut self, index: usize, place: &Path, why: &str) {
        self.files.insert(index, (place.into(), false));
        self.kept.push((place.into(), why.to_string()));
    }

    /// In one text, when a file stays.
    fn said(self) -> Result<Vec<usize>, String> {
        let mut reasons: Vec<(String, Vec<String>)> = Vec::new();
        for (place, why) in self.kept {
            let place = place.display().to_string();
            match reasons.iter_mut().find(|(r, _)| *r == why) {
                Some((_, places)) => places.push(place),
                None => reasons.push((why, vec![place])),
            }
        }
        if reasons.is_empty() {
            return Ok(self.again);
        }
        let told = |(why, places): &(String, Vec<String>)| format!("It is off the list, but was not deleted and is still on the disk, because {why}: {}", places.join(", "));
        Err(reasons.iter().map(told).collect::<Vec<_>>().join(" "))
    }
}

impl Links {
    /// Takes files out of the choice, the last one with the download.
    pub(in crate::links) async fn let_go_files(&self, gid: &str, files: &[usize], delete_from_disk: bool) -> Result<(), String> {
        self.let_go_for(None, gid, files, delete_from_disk).await.map(|_| ())
    }

    /// The same for the submission `by`: what the owner or another one asked for up to this moment stays (#983). Gives the files that went.
    pub(in crate::links) async fn let_go_for(&self, by: Option<&str>, gid: &str, files: &[usize], delete_from_disk: bool) -> Result<Vec<usize>, String> {
        let (mut went, gone) = self.let_them_go(by, gid, Some(files), delete_from_disk).await?;
        let again = gone.said()?;
        went.retain(|n| !again.contains(n));
        Ok(went)
    }

    /// The whole download, with all files that are in the list (#1003). What was taken off the list before stays on the disk.
    pub(in crate::links) async fn let_go_whole(&self, gid: &str, delete_from_disk: bool) -> Result<Gone, String> {
        let (_, mut gone) = self.let_them_go(None, gid, None, delete_from_disk).await?;
        let again = std::mem::take(&mut gone.again);
        if !again.is_empty() {
            let now = self.store().id_now(gid);
            for f in self.torrent_files(&now).await.unwrap_or_default().iter().filter(|f| again.contains(&f.index)) {
                gone.stay(&[f], "it was chosen again meanwhile");
            }
        }
        Ok(gone)
    }

    /// `files`: None for the whole download.
    async fn let_them_go(&self, by: Option<&str>, gid: &str, files: Option<&[usize]>, delete_from_disk: bool) -> Result<(Vec<usize>, Gone), String> {
        let turn = self.torrents.turn.lock().await;
        let (d, placed, turn) = self.row_with_places(gid, turn).await?;
        let there = chosen(&d);
        let whole = files.is_none();
        if whole && hash(&d).is_empty() && !d["bittorrent"].is_object() {
            return Err("This is no torrent".into());
        }
        let visible: Vec<usize> = there.iter().map(|f| f.index).filter(|n| !self.store().torrent(gid).is_some_and(|t| t.hides(*n))).collect();
        let files = files.unwrap_or(&visible);
        let went = match by {
            Some(id) => self.free_now(id, gid, files).await?,
            None => files.to_vec(),
        };
        let files = went.as_slice();
        let theirs: Vec<&TorrentFile> = there.iter().filter(|f| files.contains(&f.index)).collect();
        if theirs.is_empty() && !whole {
            return Ok((went, Gone::default()));
        }
        let hidden = |n: usize| self.store().torrent(gid).is_some_and(|t| t.hides(n));
        let left: Vec<usize> = there.iter().map(|f| f.index).filter(|n| !files.contains(n)).collect();
        // Out of his sight, but a program still waits for it.
        let waited = |n: usize| there.iter().any(|f| f.index == n && f.state != "complete") && self.programs.waits_for(gid, n);
        let last = left.iter().all(|n| hidden(*n) && !waited(*n));
        let mut proof = if delete_from_disk { self.evidence(gid).await } else { Evidence::default() };
        if last {
            self.take_away(gid, delete_from_disk.then_some(&mut proof)).await?;
            self.keep_torrent(gid, hash(&d), |t| {
                t.let_go(files);
                (t.whole, t.listed, t.own, t.cleared, t.gone) = Default::default();
            })?;
        } else if live(&d) {
            let before = self.keep_torrent(gid, hash(&d), |t| take_out(t, files, &there))?;
            if let Err(e) = self.narrow(gid, files, &left).await {
                self.keep_as_before(before);
                return Err(e);
            }
        } else {
            self.keep_torrent(gid, hash(&d), |t| {
                take_out(t, files, &there);
                t.gone.extend(files);
            })?;
        }
        let _ = self.rpc.save_session().await;
        let mut gone = Gone::default();
        let all = if whole { theirs.clone() } else { Vec::new() };
        if delete_from_disk {
            let unknown: Vec<&TorrentFile> = theirs.iter().copied().filter(|f| !f.claimed).collect();
            gone = self.delete_when_certain(gid, theirs, &proof, last, whole.then_some(&d), turn).await;
            // A write that did not end may still make such a file.
            if let Err(why) = placed {
                let unnamed: Vec<&TorrentFile> = unknown.into_iter().filter(|f| !gone.files.contains_key(&f.index)).collect();
                gone.stay(&unnamed, why);
            }
        }
        for f in all.into_iter().filter(|f| !gone.again.contains(&f.index)) {
            // None of these was named: nothing lay there, or nothing was to be deleted.
            gone.files.entry(f.index).or_insert_with(|| (f.place.clone(), delete_from_disk));
        }
        Ok((went, gone))
    }

    /// The row of a torrent, once a file that has just got a place is there or has another name (#971), or why that is not known.
    async fn row_with_places<'a>(&'a self, gid: &str, turn: MutexGuard<'a, ()>) -> Result<(Value, Result<(), &'static str>, MutexGuard<'a, ()>), String> {
        let d = self.torrent_row(gid).await?;
        if d["status"] != "active" || chosen(&d).iter().all(|f| f.claimed) {
            return Ok((d, Ok(()), turn));
        }
        // Other torrents need not wait for this one's disk.
        drop(turn);
        let placed = self.settled(gid, false).await;
        let turn = self.torrents.turn.lock().await;
        Ok((self.torrent_row(gid).await?, placed, turn))
    }

    /// Deletes files that a torrent has let go, once nothing writes to them any more. Gives those that were chosen again meanwhile and stay.
    pub(in crate::links) async fn delete_when_written(&self, gid: &str, files: Vec<&TorrentFile>, proof: &Evidence, turn: MutexGuard<'_, ()>) -> Result<Vec<usize>, String> {
        self.delete_when_certain(gid, files, proof, false, None, turn).await.said()
    }

    /// Nothing is deleted on an answer that is lost or says neither. `taken`: the download was taken away with its last file. `whole`: the
    /// row, when the owner removed all of it.
    async fn delete_when_certain(&self, gid: &str, files: Vec<&TorrentFile>, proof: &Evidence, taken: bool, whole: Option<&Value>, turn: MutexGuard<'_, ()>) -> Gone {
        let mut gone = Gone::default();
        // What lies at the place of the others is not of this download (#971). It is named when the list showed it as the download's.
        let (mut files, others): (Vec<&TorrentFile>, Vec<&TorrentFile>) = files.into_iter().partition(|f| f.claimed || proof.of(f.index).is_some());
        let shown: Vec<&TorrentFile> = others.into_iter().filter(|f| (whole.is_some() || f.state == "complete") && !matches!(Stamp::of(&f.place), Ok(None))).collect();
        gone.stay(&shown, UNPROVEN);
        let control = whole.filter(|_| taken);
        if files.is_empty() && control.is_none() {
            return gone;
        }
        // Other torrents need not wait for this one's disk.
        drop(turn);
        let written = self.settled(gid, taken).await;
        let _turn = self.torrents.turn.lock().await;
        let certain = match self.still_chosen(gid).await {
            // Chosen again meanwhile, it stays.
            Ok(again) => {
                gone.again = files.iter().map(|f| f.index).filter(|n| again.contains(n)).collect();
                files.retain(|f| !again.contains(&f.index));
                written
            }
            Err(why) => Err(written.err().unwrap_or(why)),
        };
        match certain {
            Ok(()) if files.is_empty() => {}
            Ok(()) => self.delete_proven(gid, &files, proof, whole.is_some(), &mut gone).await,
            Err(why) => gone.stay(&files, why),
        }
        // In the same turn: until its end nobody adds the torrent again.
        if let Some(d) = control {
            self.delete_control(d, certain, &mut gone).await;
        }
        gone
    }

    /// Only what the engine names, where it has it now. What lies where the list had shown the file is not touched. The caller has the turn.
    async fn delete_proven(&self, gid: &str, files: &[&TorrentFile], proof: &Evidence, whole: bool, gone: &mut Gone) {
        let Ok(places) = self.places_of_others(gid).await else {
            return gone.stay(files, UNREAD);
        };
        let now = self.store().id_now(gid);
        let last = match self.claimed_now(&now).await {
            Ok(last) => last.unwrap_or_default(),
            Err(why) => return gone.stay(files, why),
        };
        // It may name no file any more that it has let go. The answer before is as good: the mark has to fit what lies there now.
        let found = |f: &TorrentFile| last.of(f.index).or_else(|| proof.of(f.index));
        // Under another path it can be the same file.
        let ids: BTreeSet<(u32, u64)> = if whole || files.iter().any(|f| found(f).is_some_and(|p| !same_place(&p.place, &f.place))) {
            places.iter().filter_map(|p| Stamp::of(Path::new(p)).ok()??.id()).collect()
        } else {
            BTreeSet::new()
        };
        for f in files.iter().copied() {
            let Some(ours) = found(f) else {
                match Stamp::of(&f.place) {
                    Ok(None) => {
                        clear_folders(&f.place, &f.name);
                        gone.files.insert(f.index, (f.place.clone(), true));
                    }
                    _ => gone.stay(&[f], UNPROVEN),
                }
                continue;
            };
            // One that stays keeps no other one on the disk.
            let done = if places.contains(&key_of(&ours.place.to_string_lossy())) || ids.contains(&ours.id) {
                Err(SHARED.to_string())
            } else if ours.place.parent().zip(f.place.parent()).is_none_or(|(now, then)| !same_place(now, then)) {
                Err("it lies in another folder now than the list said".into())
            } else {
                delete_only(&ours.place, |there| ours.is(there)).await
            };
            match done {
                Ok(there) => {
                    clear_folders(&ours.place, &f.name);
                    gone.files.insert(f.index, (ours.place.clone(), true));
                    gone.deleted.extend(there.then(|| ours.place.clone()));
                }
                Err(why) => gone.stays(f.index, &ours.place, &why),
            }
        }
    }

    /// What the download has chosen now, under the id it has now; nothing when it is gone or waits for a choice.
    async fn still_chosen(&self, gid: &str) -> Result<BTreeSet<usize>, &'static str> {
        let (now, moving) = {
            let s = self.store();
            let now = s.id_now(gid);
            let moving = s.moving.contains_key(gid) || s.moving.contains_key(&now);
            (now, moving)
        };
        if moving {
            return Err("its download is being added again this moment");
        }
        match self.rpc.call_checked("aria2.tellStatus", vec![json!(now), json!(KEYS)]).await {
            Ok(d) if d["pathweftChoose"] == "true" || d["status"] == "removed" => Ok(BTreeSet::new()),
            Ok(d) if d["pathweftFiles"]["selected"].is_array() => {
                let s = self.store();
                let gone = s.torrent(&now).map(|t| &t.gone);
                Ok(chosen(&d).iter().map(|f| f.index).filter(|n| !gone.is_some_and(|g| g.contains(n))).collect())
            }
            Err(CallError::Rejected(e)) if not_there(&e) => Ok(BTreeSet::new()),
            _ => Err(UNREAD),
        }
    }

    /// Where the files of the other downloads lie, of torrents the chosen ones: the torrent may have been added anew meanwhile.
    async fn places_of_others(&self, gid: &str) -> Result<BTreeSet<String>, String> {
        let all = self.everything().await?;
        let s = self.store();
        let now = s.id_now(gid);
        let mut places = BTreeSet::new();
        for d in all.iter().filter(|d| d["gid"] != now.as_str() && d["gid"] != gid && d["status"] != "removed" && d["pathweftChoose"] != "true") {
            let gone = s.torrent(d["gid"].as_str().unwrap_or("")).map(|t| &t.gone);
            if let (true, Some(path)) = (d["pathweftFiles"]["selected"].is_null(), d["pathweftFiles"]["first"]["path"].as_str().filter(|p| !p.is_empty())) {
                places.insert(key_of(&path.replace('/', "\\")));
            }
            places.extend(chosen(d).iter().filter(|f| !gone.is_some_and(|g| g.contains(&f.index))).map(|f| key_of(&f.place.to_string_lossy())));
        }
        Ok(places)
    }

    /// A write that began before a file was let go would make it again. The engine says when there is none left, or that the download is
    /// gone. Otherwise the reason why that is not known.
    async fn settled(&self, gid: &str, taken: bool) -> Result<(), &'static str> {
        let (mut lost, since) = (0, tokio::time::Instant::now());
        loop {
            if self.torrents.stop.load(SeqCst) {
                return Err("the downloads service stopped before the engine said that nothing is written to it any more");
            }
            let slow = match self.rpc.call_checked("aria2.tellStatus", vec![json!(gid), json!(["status", "pathweftFiles"])]).await {
                Ok(d) if taken && live(&d) => "the engine has not ended its download yet",
                Ok(d) if d["pathweftFiles"]["settled"] == true => return Ok(()),
                Ok(d) if d["pathweftFiles"]["settled"] == false => "a write to it did not end",
                Err(CallError::Rejected(e)) if not_there(&e) => return Ok(()),
                Err(CallError::Uncertain(_)) if lost < 2 => {
                    lost += 1;
                    tokio::time::sleep(Duration::from_millis(50)).await;
                    continue;
                }
                _ => return Err("the engine did not say whether it is still being written"),
            };
            if since.elapsed() >= LAST_WRITE {
                return Err(slow);
            }
            lost = 0;
            tokio::time::sleep(Duration::from_millis(50)).await;
        }
    }

    async fn narrow(&self, gid: &str, files: &[usize], left: &[usize]) -> Result<(), String> {
        let mut set = self.set_for(gid).await?;
        set.paused.retain(|n| !files.contains(n));
        set.priority.retain(|n, _| !files.contains(n));
        set.places.retain(|n, _| !files.contains(n));
        let change = json!({ SELECT: list(left.iter().copied()), PAUSED: list(set.paused), PRIORITY: as_lines(&set.priority), PLACES: as_lines(&set.places) });
        self.change_files(gid, change).await.map_err(said)
    }
}

/// Where the engine keeps from what it goes on with this row: beside the torrent's folder, or beside its only file. Nothing while the row
/// does not say it yet.
fn controls_of(d: &Value) -> BTreeSet<PathBuf> {
    let Some((dir, name)) = d["dir"].as_str().zip(d["bittorrent"]["info"]["name"].as_str()) else { return BTreeSet::new() };
    let top = Path::new(&dir.replace('/', "\\")).join(name);
    let files = chosen(d);
    let alone = if let [f] = files.as_slice() { Some(f.place.clone()) } else { None };
    [Some(top), alone].into_iter().flatten().map(|p| ControlFile::control_path_for(&p)).collect()
}

impl Links {
    /// What the engine kept beside the files to go on with, when it names this torrent and no other row or job of it is left (#1008). The caller
    /// has the turn. `certain`: whether nothing writes to it any more.
    async fn delete_control(&self, d: &Value, certain: Result<(), &'static str>, gone: &mut Gone) {
        let mut places = controls_of(d);
        if chosen(d).len() == 1 {
            // Its only file can have got another name since that row was read.
            places.extend(gone.deleted.iter().chain(gone.kept.iter().map(|(p, _)| p)).map(|p| ControlFile::control_path_for(p)));
        }
        for place in places {
            // The look comes before what it says.
            let Ok(Some(there)) = Stamp::of(&place) else { continue };
            let Ok(Some(control)) = ControlFile::load(&place).await else { continue };
            let named = control.torrent_info_hash().map(|h| h.iter().map(|b| format!("{b:02x}")).collect::<String>());
            if named.is_none_or(|h| !h.eq_ignore_ascii_case(hash(d))) {
                continue;
            }
            let free = match certain {
                Ok(()) => self.nobody_goes_on_from(d).await,
                Err(why) => Err(why),
            };
            let done = match free {
                Ok(()) => delete_only(&place, |now| *now == there).await,
                Err(why) => Err(why.into()),
            };
            match done {
                Ok(there) => gone.deleted.extend(there.then_some(place)),
                Err(why) => gone.kept.push((place, why)),
            }
        }
    }

    /// An earlier version left several rows of one torrent (TORR-11). Whether two folders are one is not asked: any other row or job of the
    /// torrent keeps it. Otherwise why it is not free.
    async fn nobody_goes_on_from(&self, d: &Value) -> Result<(), &'static str> {
        let all = self.everything().await.map_err(|_| "the engine did not say whether another download goes on from it")?;
        let same = |h: &str| h.eq_ignore_ascii_case(hash(d));
        // The row that just went can still be told for a moment, as removed.
        let row = |o: &Value| same(hash(o)) && !(o["status"] == "removed" && o["gid"] == d["gid"]);
        let s = self.store();
        // One that is being added is in no list until the engine has it.
        let added = s.torrents.iter().any(|t| same(&t.hash) && (t.gid.is_empty() || s.moving.iter().any(|(old, m)| *old == t.gid || m.to == t.gid)));
        let unknown = s.moving.iter().any(|(old, m)| !all.iter().any(|o| o["gid"] == old.as_str() || o["gid"] == m.to.as_str()));
        // A job gets its hash only when it is its turn.
        let job = s.jobs.iter().any(|j| match &j.work {
            work @ (Work::Magnet { .. } | Work::Torrent { .. }) if j.hash.is_empty() => { let h = hash_of(work); h.is_empty() || same(&h) }
            _ => same(&j.hash),
        });
        if added || unknown || job || all.iter().any(row) { Err(GOES_ON) } else { Ok(()) }
    }
}

/// All files but these are the owner's now, when all of them were.
fn take_out(t: &mut Kept, files: &[usize], there: &[TorrentFile]) {
    if std::mem::take(&mut t.whole) {
        t.own.extend(there.iter().map(|f| f.index));
    }
    t.let_go(files);
}

/// The folders of the torrent that are empty once this file is gone.
fn clear_folders(place: &Path, name: &str) {
    let inside = key_of(name);
    if inside.contains('\\') && key_of(&place.to_string_lossy()).ends_with(&format!("\\{inside}")) {
        let folders = place.ancestors().skip(1).take(inside.matches('\\').count());
        for folder in folders {
            if std::fs::remove_dir(folder).is_err() {
                break;
            }
        }
    }
}
