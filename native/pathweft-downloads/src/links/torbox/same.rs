//! One torrent that is asked of TorBox more than once (docs/DOWNLOADS-TORRENTS.md, TORR-08): the first job stands for all of them, so TorBox is
//! asked once and the list has one row. The others are kept aside with what they want, and become jobs again when TorBox has the files.

use super::*;
use crate::links::torrent_files::{TorrentFile, Want};

/// What is kept of torrents in TorBox beside the jobs.
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub(in crate::links) struct Kept {
    /// By the id of the job that stands for them.
    #[serde(default, skip_serializing_if = "BTreeMap::is_empty")]
    aside: BTreeMap<String, Vec<Job>>,
    /// The torrents whose files are fetched, by their number in TorBox.
    #[serde(default, skip_serializing_if = "BTreeMap::is_empty")]
    sets: BTreeMap<u64, Set>,
    /// Files on their way that are wanted at another place too: they are copied there once they are complete.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    copies: Vec<ToCopy>,
}

/// The job or download that fetches a file, and the other place for it.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub(super) struct ToCopy {
    pub of: String,
    pub place: PathBuf,
    /// The owner asked for it.
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub own: bool,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
struct Set {
    name: String,
    hash: String,
    /// The paths in the torrent, by TorBox's numbers.
    files: BTreeMap<u64, String>,
}

impl Kept {
    pub(in crate::links) fn is_empty(&self) -> bool {
        self.aside.is_empty() && self.sets.is_empty() && self.copies.is_empty()
    }

    /// A job or download goes on under another id.
    pub(in crate::links) fn follow(&mut self, old: &str, new: &str) {
        self.copies.iter_mut().filter(|c| c.of == old).for_each(|c| c.of = new.into());
    }

    pub(super) fn copy(&mut self, one: ToCopy) {
        let same = |c: &&mut ToCopy| c.of == one.of && key_of(&c.place.to_string_lossy()) == key_of(&one.place.to_string_lossy());
        match self.copies.iter_mut().find(same) {
            Some(c) => c.own |= one.own,
            None => self.copies.push(one),
        }
    }

    /// The jobs that are kept aside, each with the one that stands for it.
    pub(in crate::links) fn rows<'a>(&'a self, jobs: &'a [Job]) -> impl Iterator<Item = (&'a Job, Option<&'a Job>)> {
        self.aside.iter().flat_map(move |(id, those)| {
            let first = jobs.iter().find(|j| j.id == *id);
            those.iter().map(move |j| (j, first))
        })
    }

    fn first_of(&self, id: &str) -> Option<String> {
        self.aside.iter().find(|(_, those)| those.iter().any(|j| j.id == id)).map(|(first, _)| first.clone())
    }
}

/// The info hash by which TorBox knows this torrent.
pub(in crate::links) fn hash_of(work: &Work) -> String {
    match work {
        Work::Magnet { link } => aria2_protocol::bittorrent::magnet::MagnetLink::parse(link).map(|m| m.info_hash_hex().to_ascii_lowercase()).unwrap_or_default(),
        Work::Torrent { path } => std::fs::read(path).ok().and_then(|b| aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(&b).ok()).map(|m| hex::encode(m.network_info_hash())).unwrap_or_default(),
        _ => String::new(),
    }
}

fn forget_file(job: &Job) {
    if let Work::Torrent { path } = &job.work {
        let _ = std::fs::remove_file(path);
    }
}

impl Store {
    /// TorBox refused the torrent: whoever waited for the same answer takes its own way now, without asking again. A paused one asks when it
    /// goes on.
    pub(super) fn refused_with(&mut self, id: &str) -> Vec<Job> {
        let those = self.through.aside.get(id).into_iter().flatten().filter(|j| !j.paused).cloned().collect();
        self.no_longer_first(id);
        those
    }

    /// The jobs that stood aside for this one are jobs of their own again, behind its place.
    pub(in crate::links) fn no_longer_first(&mut self, id: &str) {
        let Some(those) = self.through.aside.remove(id) else { return };
        let at = self.jobs.iter().position(|j| j.id == id).map_or(self.jobs.len(), |at| at + 1);
        self.jobs.splice(at..at, those);
    }

    /// `other`, kept aside so far, stands for the torrent from now on, with all that TorBox has done.
    fn change_first(&mut self, first: &str, other: &str) -> bool {
        let Some(at) = self.jobs.iter().position(|j| j.id == first) else { return false };
        let Some(mut those) = self.through.aside.remove(first) else { return false };
        let Some(n) = those.iter().position(|j| j.id == other) else {
            self.through.aside.insert(first.into(), those);
            return false;
        };
        let old = &self.jobs[at];
        let mut new = those.remove(n);
        (new.step, new.remote, new.hash, new.missing_polls, new.after, new.tries) = (old.step, old.remote, old.hash.clone(), old.missing_polls, old.after, old.tries);
        (new.progress, new.remote_sample, new.size, new.note) = (old.progress, old.remote_sample, old.size, old.note.clone());
        new.torbox_recovery.clone_from(&old.torbox_recovery);
        if new.torbox_on_hold() { new.failure_episode.clone_from(&old.failure_episode); }
        those.push(std::mem::replace(&mut self.jobs[at], new));
        self.through.aside.insert(other.into(), those);
        true
    }
}

impl Links {
    /// A torrent that is on its way to TorBox already is not sent there again. Paused ones stay as they are: whoever paused them, they join when
    /// they go on.
    pub(super) fn join_same(&self) {
        let mut store = self.store();
        let s = &mut *store;
        let mut changed = false;
        let agrees = |j: &Job| j.asked.as_ref().is_none_or(|a| self.torrent_intent_agrees(a, &j.id));
        // A disagreement blocks the representative, not its accepted remote identity.
        // Leave followers attached instead of turning them into independent creates.
        let known: HashMap<String, bool> = s.jobs.iter().map(|j| (j.id.clone(), j.step == Step::Failed && !j.torbox_on_hold() && agrees(j))).collect();
        for id in s.through.aside.keys().cloned().collect::<Vec<_>>() {
            match known.get(&id) {
                // The owner took the row off the list, and with it the download for all.
                None => s.through.aside.remove(&id).into_iter().flatten().for_each(|j| forget_file(&j)),
                Some(true) => s.no_longer_first(&id),
                Some(false) => continue,
            }
            changed = true;
        }
        for j in s.jobs.iter_mut().filter(|j| j.hash.is_empty() && !j.paused && j.step == Step::Waiting && matches!(j.work, Work::Magnet { .. } | Work::Torrent { .. }) && agrees(j)) {
            j.hash = hash_of(&j.work);
        }
        let open = |j: &Job| !j.torbox_on_hold() && !j.paused && agrees(j) && !j.hash.is_empty() && matches!(j.work, Work::Magnet { .. } | Work::Torrent { .. }) && matches!(j.step, Step::Waiting | Step::Sending | Step::Fetching);
        let mut first: HashMap<String, (String, bool)> = HashMap::new();
        for j in s.jobs.iter().filter(|j| open(j)) {
            let sent = j.step != Step::Waiting;
            let of = first.entry(j.hash.clone()).or_insert_with(|| (j.id.clone(), sent));
            // One that TorBox has already goes before one that waits.
            if sent && !of.1 {
                *of = (j.id.clone(), true);
            }
        }
        let mut at = 0;
        while at < s.jobs.len() {
            let j = &s.jobs[at];
            let Some((to, _)) = first.get(&j.hash).filter(|(to, _)| open(j) && *to != j.id).cloned() else {
                at += 1;
                continue;
            };
            let j = s.jobs.remove(at);
            let mut those = s.through.aside.remove(&j.id).unwrap_or_default();
            those.insert(0, j);
            s.through.aside.entry(to).or_default().extend(those);
            changed = true;
        }
        let there: HashSet<u64> = s.jobs.iter().filter_map(|j| if let Work::File { source } = &j.work { Some(source) } else { None }).chain(s.downloads.values().map(|h| &h.source)).filter_map(|source| if let Source::TorBox { section: Section::Torrents, id, .. } = source { Some(*id) } else { None }).collect();
        let sets = s.through.sets.len();
        s.through.sets.retain(|id, _| there.contains(id));
        if changed || s.through.sets.len() != sets {
            let _ = self.write(s);
        }
    }

    /// TorBox has the files: whoever waited for the same torrent takes its own. Gives the jobs that are ready, the first one first.
    pub(super) fn ready_jobs(&self, job: &Job, e: &Entry) -> Vec<Job> {
        let mut s = self.store();
        let Some(first) = s.jobs.iter().find(|j| j.id == job.id && !j.paused && !j.torbox_on_hold()).cloned() else { return Vec::new() };
        let mut ready = vec![first];
        if let Some(those) = s.through.aside.get_mut(&job.id) {
            for j in those.iter_mut() {
                (j.step, j.remote, j.hash, j.missing_polls) = (Step::Fetching, Some(e.id), e.hash.clone(), 0);
            }
            ready.extend(those.iter().filter(|j| !j.paused).cloned());
            s.no_longer_first(&job.id);
        }
        ready
    }

    /// A program wants a file of TorBox at this place too.
    pub(in crate::links) fn copy_to(&self, of: &str, place: &str) -> Result<(), String> {
        self.change_copies(|k| k.copy(ToCopy { of: of.into(), place: place.into(), own: false }))?;
        self.hand_copies();
        Ok(())
    }

    /// No program wants it there any more.
    pub(in crate::links) fn forget_copy(&self, of: &str, place: &str) -> Result<(), String> {
        self.change_copies(|k| k.copies.retain(|c| c.own || c.of != of || key_of(&c.place.to_string_lossy()) != key_of(place)))
    }

    fn change_copies(&self, change: impl FnOnce(&mut Kept)) -> Result<(), String> {
        let mut s = self.store();
        let before = s.through.copies.clone();
        change(&mut s.through);
        if s.through.copies != before && let Err(e) = self.write(&mut s) {
            tracing::warn!("{e}");
            s.through.copies = before;
            return Err("The list of downloads could not be saved, so nothing was changed".into());
        }
        Ok(())
    }

    /// What is complete by now is copied to the other places by the one who makes the copies of torrents.
    pub(in crate::links) fn hand_copies(&self) {
        let all = self.store().through.copies.clone();
        for c in all {
            if let Ok(Some((from, name, length))) = self.finished.file(&c.of) {
                let file = TorrentFile { index: ALONE, name, place: from.into(), length, done: length, state: "complete", error: String::new(), priority: String::new(), own: false, claimed: true, asked: None };
                if self.keep_torrent(&c.of, "", |t| t.want(&[Want { index: ALONE, place: Some(c.place.clone()), own: c.own }], &[file])).is_err() {
                    continue; // the next round does it
                }
                self.torrents.copies.notify_one();
            } else {
                let s = self.store();
                if s.jobs.iter().any(|j| j.id == c.of) || s.downloads.contains_key(&c.of) || s.in_moves().any(|id| *id == c.of) {
                    continue;
                }
            }
            // An id that changed meanwhile is another entry, which stays.
            let _ = self.change_copies(|k| k.copies.retain(|o| *o != c));
        }
    }

    /// The files that are fetched of a torrent in TorBox.
    pub(super) fn note_set(s: &mut Store, e: &Entry, files: &[&crate::torbox::File]) {
        let set = s.through.sets.entry(e.id).or_default();
        (set.name, set.hash) = (e.name.clone(), e.hash.clone());
        set.files.extend(files.iter().map(|f| (f.id, without_root(&torbox_path(f), &e.name))));
    }

    /// A program pauses or resumes its part of a torrent that others wait for too. False: the job is its own.
    pub(in crate::links) fn pause_shared_job(&self, id: &str, paused: bool) -> Result<bool, String> {
        let mut s = self.store();
        let before = (s.jobs.clone(), s.through.clone());
        if let Some(first) = s.through.first_of(id) {
            if s.jobs.iter().any(|j| j.id == first && j.torbox_on_hold()) && !paused {
                return Ok(true); // Resume is not a release of a saved remote hold.
            }
            if let Some(j) = s.through.aside.get_mut(&first).and_then(|those| those.iter_mut().find(|j| j.id == id)) {
                j.paused = paused;
            }
            if !paused && s.jobs.iter().any(|j| j.id == first && j.paused) {
                s.change_first(&first, id);
            }
        } else {
            let next = s.through.aside.get(id).filter(|_| paused && !s.jobs.iter().any(|j| j.id == id && j.torbox_on_hold())).and_then(|those| those.iter().find(|j| !j.paused)).map(|j| j.id.clone());
            let Some(next) = next else { return Ok(false) };
            if let Some(j) = s.jobs.iter_mut().find(|j| j.id == id) {
                j.paused = true;
            }
            s.change_first(id, &next);
        }
        if let Err(e) = self.write(&mut s) {
            tracing::warn!("{e}");
            (s.jobs, s.through) = before;
            return Err("The list of downloads could not be saved, so nothing was changed".into());
        }
        drop(s);
        self.wake_all();
        Ok(true)
    }

    /// A program lets go of its part. False: nobody else waits for this torrent.
    pub(in crate::links) fn leave_shared_job(&self, id: &str) -> bool {
        let mut s = self.store();
        let next = s.through.aside.get(id).and_then(|those| those.iter().find(|j| !j.paused).or(those.first())).map(|j| j.id.clone());
        let first = match next {
            Some(next) if s.change_first(id, &next) => Some(next),
            _ => s.through.first_of(id),
        };
        let Some(first) = first else { return false };
        if let Some(those) = s.through.aside.get_mut(&first) {
            those.iter().filter(|j| j.id == id).for_each(forget_file);
            those.retain(|j| j.id != id);
        }
        s.through.aside.retain(|_, those| !those.is_empty());
        if let Err(e) = self.write(&mut s) {
            tracing::warn!("{e}");
        }
        true
    }

    /// For the page: `{ <TorBox's number>: { name, hash, files: { <job or download>: <path in the torrent> } } }`.
    pub(in crate::links) fn torbox_sets(s: &Store) -> Value {
        let jobs = s.jobs.iter().filter_map(|j| if let Work::File { source } = &j.work { Some((&j.id, source)) } else { None });
        let mut files: BTreeMap<u64, BTreeMap<&str, &str>> = BTreeMap::new();
        for (row, source) in jobs.chain(s.downloads.iter().map(|(gid, h)| (gid, &h.source))) {
            if let Source::TorBox { section: Section::Torrents, id, file } = source
                && let Some(path) = s.through.sets.get(id).and_then(|set| set.files.get(file))
            {
                files.entry(*id).or_default().insert(row, path);
            }
        }
        json!(files.into_iter().map(|(id, files)| (id.to_string(), json!({ "name": s.through.sets[&id].name, "hash": s.through.sets[&id].hash, "files": files }))).collect::<Map<String, Value>>())
    }
}

#[cfg(test)]
mod tests;
