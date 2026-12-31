//! Files that leave a torrent, and with them the disk when nothing writes to them any more and nobody else has them.

use super::evidence::{Evidence, Stamp};
use super::*;
use std::sync::atomic::Ordering::SeqCst;
use tokio::sync::MutexGuard;

/// A write that takes longer is not waited for: a drive that sleeps is back by then, one that was unplugged never is.
const LAST_WRITE: Duration = Duration::from_secs(30);
const UNREAD: &str = "the engine did not say whether it was chosen again";

impl Links {
    /// Takes files out of the choice, the last one with the download.
    pub(in crate::links) async fn let_go_files(&self, gid: &str, files: &[usize], delete_from_disk: bool) -> Result<(), String> {
        self.let_go_for(None, gid, files, delete_from_disk).await.map(|_| ())
    }

    /// The same for the submission `by`: what the owner or another one asked for up to this moment stays (#983). Gives the files that went.
    pub(in crate::links) async fn let_go_for(&self, by: Option<&str>, gid: &str, files: &[usize], delete_from_disk: bool) -> Result<Vec<usize>, String> {
        let turn = self.torrents.turn.lock().await;
        let (d, placed, turn) = self.row_with_places(gid, turn).await?;
        let there = chosen(&d);
        let mut went = match by {
            Some(id) => self.free_now(id, gid, files).await?,
            None => files.to_vec(),
        };
        let files = went.clone();
        let files = files.as_slice();
        let theirs: Vec<&TorrentFile> = there.iter().filter(|f| files.contains(&f.index)).collect();
        if theirs.is_empty() {
            return Ok(went);
        }
        let hidden = |n: usize| self.store().torrent(gid).is_some_and(|t| t.hides(n));
        let left: Vec<usize> = there.iter().map(|f| f.index).filter(|n| !files.contains(n)).collect();
        // Out of his sight, but a program still waits for it.
        let waited = |n: usize| there.iter().any(|f| f.index == n && f.state != "complete") && self.programs.waits_for(gid, n);
        let last = left.iter().all(|n| hidden(*n) && !waited(*n));
        let mut proof = if delete_from_disk { self.evidence(gid, &theirs).await } else { Evidence::default() };
        if last {
            self.take_away(gid, delete_from_disk.then_some((theirs.as_slice(), &mut proof))).await?;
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
        if delete_from_disk {
            let unknown: Vec<&TorrentFile> = theirs.iter().copied().filter(|f| !f.claimed).collect();
            let again = self.delete_when_certain(gid, theirs, &proof, last, turn).await?;
            went.retain(|n| !again.contains(n));
            // A write that did not end may still make such a file.
            if let (Err(why), false) = (placed, unknown.is_empty()) {
                return Err(stay(&unknown, why));
            }
        }
        Ok(went)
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
        self.delete_when_certain(gid, files, proof, false, turn).await
    }

    /// Nothing is deleted on an answer that is lost or says neither. `taken`: the download was taken away with its last file.
    async fn delete_when_certain(&self, gid: &str, mut files: Vec<&TorrentFile>, proof: &Evidence, taken: bool, turn: MutexGuard<'_, ()>) -> Result<Vec<usize>, String> {
        // What lies at the place of the others is not of this download (#971).
        files.retain(|f| f.claimed);
        if files.is_empty() {
            return Ok(Vec::new());
        }
        // Other torrents need not wait for this one's disk.
        drop(turn);
        let written = self.settled(gid, taken).await;
        let _turn = self.torrents.turn.lock().await;
        let again: Vec<usize> = match self.still_chosen(gid).await {
            // Chosen again meanwhile, it stays.
            Ok(again) => files.iter().map(|f| f.index).filter(|n| again.contains(n)).collect(),
            Err(why) => return Err(stay(&files, written.err().unwrap_or(why))),
        };
        files.retain(|f| !again.contains(&f.index));
        if files.is_empty() {
            return Ok(again);
        }
        if let Err(why) = written {
            return Err(stay(&files, why));
        }
        let Ok(places) = self.places_of_others(gid).await else { return Err(stay(&files, UNREAD)) };
        let (kept, free): (Vec<&TorrentFile>, Vec<&TorrentFile>) = files.iter().copied().partition(|f| places.contains(&key_of(&f.place.to_string_lossy())));
        let now = self.store().id_now(gid);
        let claimed = match self.claimed_now(&now).await {
            Ok(claimed) => claimed,
            Err(why) => return Err(stay(&files, why)),
        };
        // One that stays keeps no other one on the disk.
        let mut errors = Vec::new();
        if !kept.is_empty() {
            errors.push(stay(&kept, "another download has it"));
        }
        for f in free {
            let gone = match proof.allows(f, claimed.as_ref()) {
                Ok(Some(ours)) => delete_file(&f.place, &f.name, Some(ours)).await,
                Ok(None) => delete_file(&f.place, &f.name, None).await,
                Err(why) => Err(stay(&[f], why)),
            };
            errors.extend(gone.err());
        }
        if errors.is_empty() { Ok(again) } else { Err(errors.join(" ")) }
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

    /// Where the files lie that the other downloads have chosen: the torrent may have been added anew meanwhile.
    async fn places_of_others(&self, gid: &str) -> Result<BTreeSet<String>, String> {
        let all = self.everything().await?;
        let s = self.store();
        let now = s.id_now(gid);
        let mut places = BTreeSet::new();
        for d in all.iter().filter(|d| d["gid"] != now.as_str() && d["gid"] != gid && d["status"] != "removed" && d["pathweftChoose"] != "true") {
            let gone = s.torrent(d["gid"].as_str().unwrap_or("")).map(|t| &t.gone);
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

fn stay(files: &[&TorrentFile], why: &str) -> String {
    let places: Vec<String> = files.iter().map(|f| f.place.display().to_string()).collect();
    format!("It is off the list, but was not deleted and is still on the disk, because {why}: {}", places.join(", "))
}

/// All files but these are the owner's now, when all of them were.
fn take_out(t: &mut Kept, files: &[usize], there: &[TorrentFile]) {
    if std::mem::take(&mut t.whole) {
        t.own.extend(there.iter().map(|f| f.index));
    }
    t.let_go(files);
}

/// Off the disk, with the folders of the torrent that are empty then. The engine may hold the file for another moment. `ours`: only this
/// file goes; None when nothing lay there.
async fn delete_file(place: &Path, name: &str, ours: Option<Stamp>) -> Result<(), String> {
    let mut tries = 0;
    loop {
        match Stamp::of(place) {
            Ok(None) => break,
            Ok(there) if there != ours => return Err(format!("It is off the list, but {} was not deleted, because another file lies there now", place.display())),
            _ => {}
        }
        match std::fs::remove_file(place) {
            Ok(()) => break,
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => break,
            Err(e) if tries >= 50 => return Err(format!("It is off the list, but {} could not be deleted: {e}", place.display())),
            Err(_) => tries += 1,
        }
        tokio::time::sleep(Duration::from_millis(100)).await;
    }
    let inside = key_of(name);
    if inside.contains('\\') && key_of(&place.to_string_lossy()).ends_with(&format!("\\{inside}")) {
        let folders = place.ancestors().skip(1).take(inside.matches('\\').count());
        for folder in folders {
            if std::fs::remove_dir(folder).is_err() {
                break;
            }
        }
    }
    Ok(())
}
