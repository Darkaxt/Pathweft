//! Files of one torrent in the engine, each with an id of its own (docs/DOWNLOADS-TORRENTS.md, TORR-08): several submissions share the
//! download, and each pauses, resumes and lets go of its own files only.

use super::*;

const COPYING: &str = "It is being copied to its folder";
const GONE: &str = "It is no longer in the list as it was; ask for the state";

/// The download behind an id.
pub(super) fn gid_of(id: &str) -> &str {
    id.split_once('#').map_or(id, |(gid, _)| gid)
}

/// The number of a file in its torrent, when the id names one.
pub(super) fn index_of(id: &str) -> Option<usize> {
    FileId::parse(id).map(|f| f.index)
}

pub(super) fn file_id(gid: &str, index: usize) -> String {
    FileId { gid: gid.into(), index }.to_string()
}

pub(super) fn same_place(a: &str, b: &str) -> bool {
    super::super::key_of(a) == super::super::key_of(b)
}

impl Seen {
    pub(super) fn has_file(&self, index: usize) -> bool {
        self.files.iter().any(|f| f.index == index && f.chosen)
    }
}

impl Item {
    /// The download still has this file; what is not known counts as there.
    pub(super) fn is_in(&self, has: &Seen) -> bool {
        index_of(&self.id).is_none_or(|n| !has.described || has.files.is_empty() || has.has_file(n))
    }

    /// The download does not pause this file.
    pub(super) fn runs_in(&self, has: &Seen) -> bool {
        index_of(&self.id).is_none() || self.own(has).is_some_and(|f| !f.paused)
    }

    /// What this file does in the download, and its error. The others of its torrent say nothing about it.
    pub(super) fn live_as(&self, has: &Seen, whole: bool) -> (Live, String) {
        let as_all = || (has.live.clone(), has.error.clone());
        if index_of(&self.id).is_none() {
            return as_all();
        }
        let Some(f) = self.own(has) else {
            // The finish history knows the download; a copy at another place is still being made then.
            let copied = self.at.is_empty() || super::whole(&self.at, self.size);
            return if copied || has.live.state != "complete" { as_all() } else { (Live { state: "waiting", note: COPYING.into(), ..has.live.clone() }, String::new()) };
        };
        let told = |state, note: &str| Live { state, note: note.into(), ..has.live.clone() };
        if whole {
            return (told("complete", ""), String::new());
        }
        let error = if !f.error.is_empty() { &f.error } else { &f.copy_error };
        if !error.is_empty() {
            return (told("failed", ""), error.clone());
        }
        if f.size > 0 && f.done >= f.size {
            return (told("waiting", COPYING), String::new());
        }
        if f.paused && matches!(has.live.state, "downloading" | "waiting") {
            return (told("paused", ""), String::new());
        }
        as_all()
    }

    /// The same for this submission, which can have paused a file that another one still wants.
    pub(super) fn state_in(&self, live: &Live) -> &'static str {
        if self.paused && matches!(live.state, "downloading" | "waiting") { "paused" } else { live.state }
    }

    fn open(&self) -> bool {
        matches!(self.state, State::Open | State::Failed)
    }
}

impl Submission {
    /// A file whose number in the torrent is known gets the id that says so; earlier versions wrote only the download's.
    pub(super) fn number_files(&mut self) -> bool {
        let mut any = false;
        for i in self.items.iter_mut().filter(|i| i.file > 0 && !i.alone && i.place.is_empty() && waiting::in_engine(&i.id) && index_of(&i.id).is_none()) {
            i.id = file_id(&i.id, i.file);
            any = true;
        }
        any
    }
}

impl Book {
    pub(super) fn number_files(&mut self) -> bool {
        self.submissions.iter_mut().fold(false, |any, s| s.number_files() | any)
    }

    /// The ids that a submission wants to go on.
    pub(super) fn run_by_somebody(&self) -> HashSet<String> {
        self.submissions.iter().flat_map(|s| &s.items).filter(|i| i.open() && !i.paused && !i.id.is_empty()).map(|i| i.id.clone()).collect()
    }

    /// Whether another submission has this file or download too, and whether one of them wants it to go on. One that takes the whole
    /// torrent takes each of its files.
    pub(super) fn others(&self, id: &str, but: &str) -> (bool, bool) {
        let has = |i: &Item| i.state != State::Cancelled && (i.id == id || i.id == gid_of(id) && i.file == 0);
        let mut there = false;
        for s in self.submissions.iter().filter(|s| s.id != but) {
            for i in s.items.iter().filter(|i| has(i) && !s.waits_for_choice(i)) {
                there = true;
                if i.open() && !i.paused {
                    return (true, true);
                }
            }
        }
        (there, false)
    }

    /// Another submission has files of this download.
    pub(super) fn shares_gid(&self, gid: &str, but: &str) -> bool {
        self.submissions.iter().any(|s| s.items.iter().any(|i| gid_of(&i.id) == gid && i.state != State::Cancelled && (s.id != but || i.shared)))
    }

    /// A file that TorBox gives by itself: another submission can come to want it, and this one still says paused then.
    pub(super) fn paused_alone(&mut self, id: &str, at: usize) {
        self.mark(id, at, |i| if i.alone && i.open() { (i.paused, i.paused_at) = (true, Some(Instant::now())) });
    }

    /// What this submission did to one of its files.
    fn mark(&mut self, id: &str, at: usize, change: impl FnOnce(&mut Item)) {
        if let Some(i) = self.submissions.iter_mut().find(|s| s.id == id).and_then(|s| s.items.get_mut(at)) {
            change(i);
        }
    }
}

/// The named files of one download: their places in the submission and their numbers in the torrent.
type Of = Vec<(usize, usize, Item)>;
type Done = HashMap<usize, Result<(), String>>;

impl Links {
    /// Pauses, resumes or lets go of files that are a part of a shared download. Tells what became of each by its place; one that is not in
    /// the answer is a download of its own.
    pub(super) async fn change_parts(&self, id: &str, action: &str, delete: bool, named: Vec<(usize, &Item)>) -> Done {
        let mut done = Done::new();
        let mut of: HashMap<String, Of> = HashMap::new();
        for (at, i) in named {
            if !(i.open() || delete && i.state == State::Complete) {
                continue;
            }
            match index_of(&i.id) {
                Some(n) => of.entry(gid_of(&i.id).into()).or_default().push((at, n, i.clone())),
                None if i.alone => {
                    if let Some(r) = self.change_alone(id, action, at, i).await {
                        done.insert(at, r);
                    }
                }
                None => {}
            }
        }
        for (gid, files) in of {
            let r = match action {
                "pause" => self.pause_part(id, &gid, &files).await,
                "resume" => self.resume_part(id, &gid, &files).await,
                _ => self.let_go_part(id, &gid, &files, delete).await,
            };
            done.extend(files.into_iter().map(|(at, ..)| (at, r.clone())));
        }
        done
    }

    /// The numbers of these files that no other submission wants to go on.
    fn only_here(&self, id: &str, gid: &str, files: &Of) -> Vec<usize> {
        let b = self.programs.book();
        files.iter().map(|(_, n, _)| *n).filter(|n| !b.others(&file_id(gid, *n), id).1).collect()
    }

    async fn pause_part(&self, id: &str, gid: &str, files: &Of) -> Result<(), String> {
        let alone = !self.programs.book().shares_gid(gid, id);
        if alone {
            // A choice that is still open would start it again.
            self.hold_choices(Some(gid)).await?;
        }
        let stop = self.only_here(id, gid, files);
        if !stop.is_empty() {
            self.pause_files(gid, &stop, true).await?;
        }
        let mut b = self.programs.book();
        for (at, ..) in files {
            b.mark(id, *at, |i| (i.paused, i.paused_at) = (true, Some(Instant::now())));
        }
        Ok(())
    }

    async fn resume_part(&self, id: &str, gid: &str, files: &Of) -> Result<(), String> {
        let status = self.rpc.tell_status(gid).await.map_err(|_| GONE)?["status"].clone();
        if status == "error" {
            self.try_again(gid).await?;
        } else {
            let numbers: Vec<usize> = files.iter().map(|(_, n, _)| *n).collect();
            let failed: Vec<Want> = files.iter().filter(|(.., i)| i.state == State::Failed).map(|(_, n, i)| i.want(*n)).collect();
            if !failed.is_empty() {
                self.want_files(gid, &failed).await?;
            }
            self.pause_files(gid, &numbers, false).await?;
            // The whole download can have been paused beside its files.
            if self.rpc.tell_status(gid).await?["status"] == "paused" && self.resume_or_leave(gid).await? {
                return Err(waiting::CHOOSE_FIRST.into());
            }
        }
        let mut b = self.programs.book();
        for (at, ..) in files {
            b.mark(id, *at, |i| {
                (i.paused, i.paused_at) = (false, None);
                if i.state == State::Failed {
                    i.state = State::Open;
                    i.error.clear();
                }
            });
        }
        Ok(())
    }

    /// Only files that nobody else wants leave the download: no other submission, and not the owner, who chose them himself.
    async fn let_go_part(&self, id: &str, gid: &str, files: &Of, delete: bool) -> Result<(), String> {
        let numbers: Vec<usize> = files.iter().map(|(_, n, _)| *n).collect();
        let free = self.let_go_numbers(id, gid, &numbers, delete).await?;
        let mut b = self.programs.book();
        for (at, n, _) in files {
            b.mark(id, *at, |i| {
                i.state = State::Cancelled;
                i.error.clear();
                if delete && free.contains(n) {
                    (i.error, i.done) = ("Its files were deleted".into(), 0);
                }
            });
        }
        Ok(())
    }

    /// Tells the numbers that left the download.
    pub(super) async fn let_go_numbers(&self, id: &str, gid: &str, files: &[usize], delete: bool) -> Result<Vec<usize>, String> {
        let there = self.torrent_files(gid).await?;
        let (mut free, mut stop, waited) = {
            let b = self.programs.book();
            let others = |n: usize| b.others(&file_id(gid, n), id);
            let his = |n: &usize| there.iter().any(|f| f.index == *n && f.own);
            let (mine, rest): (Vec<usize>, Vec<usize>) = files.iter().copied().filter(|n| !his(n)).partition(|n| !others(*n).0);
            let waited = b.submissions.iter().any(|s| s.id != id && s.items.iter().any(|i| gid_of(&i.id) == gid && s.row_for_all(i)));
            (mine, rest.into_iter().filter(|n| !others(*n).1).collect::<Vec<_>>(), waited)
        };
        // Its last file would take the download along, from which somebody still waits to choose.
        if waited && there.iter().all(|f| free.contains(&f.index)) {
            stop.append(&mut free);
        }
        // Who is left has paused these.
        if !stop.is_empty() {
            self.pause_files(gid, &stop, true).await?;
        }
        if !free.is_empty() {
            self.let_go_files(gid, &free, delete).await?;
        }
        Ok(free)
    }

    /// After files of a shared download were asked for: they run although another submission paused them, or they wait when this one is paused
    /// and nobody else wants them, the owner included.
    pub(super) async fn run_or_stop(&self, id: &str, gid: &str, files: &[usize], stop: bool) -> Result<(), String> {
        let his: HashSet<usize> = if stop { self.torrent_files(gid).await?.into_iter().filter(|f| f.own).map(|f| f.index).collect() } else { HashSet::new() };
        let these: Vec<usize> = {
            let b = self.programs.book();
            let own = |n: usize| b.submissions.iter().any(|s| s.id == id && s.items.iter().any(|i| i.paused && i.id == file_id(gid, n)));
            files.iter().copied().filter(|n| {
                let (there, runs) = b.others(&file_id(gid, *n), id);
                !runs && if stop { !his.contains(n) } else { there && !own(*n) }
            }).collect()
        };
        if these.is_empty() { Ok(()) } else { self.pause_files(gid, &these, stop).await }
    }

    /// A file that TorBox gives as a download of its own, when another submission has it too. None: it is this one's alone.
    async fn change_alone(&self, id: &str, action: &str, at: usize, i: &Item) -> Option<Result<(), String>> {
        let (there, runs) = self.programs.book().others(&i.id, id);
        if !there && !i.paused || !i.open() {
            return None;
        }
        let r = match action {
            "pause" if runs => Ok(()),
            "pause" => self.pause_once(&i.id, true).await,
            "resume" if i.state == State::Open => self.pause_once(&i.id, false).await,
            "cancel" if !runs => self.pause_once(&i.id, true).await,
            _ => return None,
        };
        // Letting go of it is done as for any download that somebody else uses.
        if r.is_ok() && action == "cancel" {
            return None;
        }
        if r.is_ok() {
            self.programs.book().mark(id, at, |i| (i.paused, i.paused_at) = (action == "pause", Some(Instant::now())));
        }
        Some(r)
    }

    async fn pause_once(&self, id: &str, paused: bool) -> Result<(), String> {
        if waiting::in_engine(id) && (self.rpc.tell_status(id).await?["status"] == "paused") == paused {
            return Ok(());
        }
        self.pause_one(id, paused).await
    }

    /// Why a copy at the place of a submission could not be made, by the file's id. Each download that has such a file is asked for once.
    pub(super) async fn failed_copies(&self, only: Option<&str>, rows: &[Value]) -> HashMap<String, String> {
        let gids: HashSet<String> = {
            let b = self.programs.book();
            let due = |i: &&Item| i.open() && !i.at.is_empty() && i.size > 0 && i.done >= i.size;
            b.submissions.iter().filter(|s| only.is_none_or(|o| s.id == o)).flat_map(|s| &s.items).filter(due).map(|i| gid_of(&i.id).to_string()).collect()
        };
        let mut errors = HashMap::new();
        for gid in gids.into_iter().filter(|gid| rows.iter().any(|d| d["gid"] == gid.as_str())) {
            for f in self.torrent_files(&gid).await.unwrap_or_default().into_iter().filter(|f| !f.error.is_empty()) {
                errors.insert(file_id(&gid, f.index), f.error);
            }
        }
        errors
    }
}

impl Item {
    /// Its number in its torrent. A file of a link list has another one there than in the list, and none before the torrent is known.
    pub(super) fn number_inside(&self) -> Option<usize> {
        index_of(&self.id).or((self.file > 0 && self.place.is_empty()).then_some(self.file))
    }

    /// Its path inside its torrent as `find` gives it, whatever its name on the disk is (TORR-13).
    pub(super) fn path_inside(&self) -> Option<&str> {
        let named = self.file > 0 && self.place.is_empty() && !self.alone;
        text(if self.inside.is_empty() && named { &self.name } else { &self.inside })
    }

    /// This file with its place in this submission.
    pub(super) fn want(&self, index: usize) -> Want {
        Want { index, place: (!self.at.is_empty()).then(|| PathBuf::from(&self.at)), own: false }
    }
}
