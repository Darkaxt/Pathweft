//! Files of one torrent in the engine, each with an id of its own (docs/DOWNLOADS-TORRENTS.md, TORR-08): several submissions share the
//! download, and each pauses, resumes and lets go of its own files only.

use super::*;
use super::lists::{Hand, Part};
use crate::links::Placed;
use crate::links::replacement::Later;
use crate::links::torbox::ALONE;
use crate::links::torrent_files::TorrentFile;

const COPYING: &str = "It is being copied to its folder";
const GONE: &str = "It is no longer in the list as it was; ask for the state";
const UNWRITTEN: &str = "It could not be written to its place";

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
            return if self.alone && has.live.state == "complete" && self.elsewhere(&has.path, &has.asked) { self.as_copy(has) } else { as_all() };
        }
        let told = |state, note: &str| Live { state, note: note.into(), ..has.live.clone() };
        let Some(f) = self.own(has) else {
            // The finish history knows the download; a copy at another place is still being made then.
            return if has.live.state == "complete" && self.elsewhere(&has.path, &has.asked) { self.as_copy(has) } else { as_all() };
        };
        if whole {
            return (told("complete", ""), String::new());
        }
        if !f.error.is_empty() {
            return (told("failed", ""), f.error.clone());
        }
        if f.undelivered {
            // The torrent has ended without it.
            return if has.live.state == "complete" { (told("failed", ""), UNWRITTEN.into()) } else { as_all() };
        }
        if self.elsewhere(&f.path, &f.asked) && (f.size > 0 && f.done >= f.size || self.copy(has).is_some_and(|p| p.error.is_some())) {
            return self.as_copy(has);
        }
        if f.paused && matches!(has.live.state, "downloading" | "waiting") {
            return (told("paused", ""), String::new());
        }
        as_all()
    }

    /// This submission wants it at another place than `path`, where the engine has it. `asked`: the place that the engine was asked for.
    pub(super) fn elsewhere(&self, path: &str, asked: &str) -> bool {
        !self.at.is_empty() && !same_place(path, &self.at) && !same_place(asked, &self.at)
    }

    /// What became of the copy for this submission.
    pub(super) fn copy<'a>(&self, has: &'a Seen) -> Option<&'a Placed> {
        let index = index_of(&self.id).unwrap_or(ALONE);
        has.placed.iter().find(|(n, p)| *n == index && same_place(&p.asked.to_string_lossy(), &self.at)).map(|(_, p)| p)
    }

    /// Another file can have had the name.
    pub(super) fn copy_path(&self, has: &Seen) -> String {
        self.copy(has).and_then(|p| p.path.as_ref()).map_or_else(|| self.at.clone(), |p| p.to_string_lossy().replace('/', "\\"))
    }

    /// The file is complete, and this submission has its copy.
    fn as_copy(&self, has: &Seen) -> (Live, String) {
        let told = |state, note: &str| Live { state, note: note.into(), ..has.live.clone() };
        match self.copy(has) {
            Some(p) if p.done => (told("complete", ""), String::new()),
            Some(Placed { error: Some(e), .. }) => (told("failed", ""), e.clone()),
            _ => (told("waiting", COPYING), String::new()),
        }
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

    /// Another submission still has to choose whether it wants this file of TorBox.
    fn unchosen_by_another(&self, id: &str, but: &str) -> bool {
        self.submissions.iter().any(|s| s.id != but && s.items.iter().any(|i| i.id == id && i.state != State::Cancelled && s.waits_for_choice(i)))
    }

    /// Another submission wants this file at this place too.
    fn place_of_others(&self, i: &Item, but: &str) -> bool {
        let same = |o: &Item| o.id == i.id && o.state != State::Cancelled && same_place(&o.at, &i.at);
        self.submissions.iter().any(|s| s.id != but && s.items.iter().any(same))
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

impl Programs {
    /// A submission has this download, or had it.
    pub(in crate::links) fn has_download(&self, gid: &str) -> bool {
        self.book().submissions.iter().flat_map(|s| &s.items).any(|i| gid_of(&i.id) == gid)
    }

    /// A file that waits for the choice of others is fetched to another place now: they get it at `place`, where it was meant to go.
    pub(in crate::links) fn place_apart(&self, id: &str, place: &Path) {
        let mut b = self.book();
        for i in b.submissions.iter_mut().flat_map(|s| &mut s.items).filter(|i| i.id == id && i.at.is_empty()) {
            i.at = place.to_string_lossy().into_owned();
        }
        drop(b);
        let _ = self.save();
    }

    /// A submission has this download, and the owner has it too.
    pub(in crate::links) fn is_shared(&self, gid: &str) -> bool {
        self.book().submissions.iter().flat_map(|s| &s.items).any(|i| gid_of(&i.id) == gid && i.shared)
    }

    /// The download `old`, whose files have no names, goes on in `new`: who has it chooses its files there as with a magnet that finds its
    /// torrent in the list. `joined`: `new` was there before.
    pub(in crate::links) fn choose_later(&self, old: &str, new: &str, l: &Later, joined: bool) {
        let mut b = self.book();
        // What no submission has is the owner's.
        let owners = joined && !b.submissions.iter().flat_map(|s| &s.items).any(|i| gid_of(&i.id) == new && i.state != State::Cancelled && !i.shared);
        for s in &mut b.submissions {
            for i in s.items.iter_mut().filter(|i| i.id == old && i.file == 0 && !i.alone && i.open()) {
                if s.parts.get(i.part).is_none() {
                    // An older form has no parts, and all of its links the number of the first.
                    s.parts.resize_with(s.parts.len().max(1), Part::default);
                    i.part = s.parts.len();
                    s.parts.push(Part { source: i.url.clone(), ..Default::default() });
                }
                let p = &mut s.parts[i.part];
                if !p.choose {
                    (p.choose, p.later) = (true, true);
                }
                (p.names, p.joined, p.hand) = (true, joined, Hand::Done);
                if p.dir.is_empty() {
                    p.dir = l.dir.to_string_lossy().into_owned();
                }
                if p.wanted.is_empty() {
                    p.wanted.clone_from(&l.files);
                }
                i.state = State::Open;
                i.shared |= owners;
                i.error.clear();
            }
        }
        drop(b);
        let _ = self.save();
    }

    /// The download is added again, and asks for its files by the names that they have now: who asked for another one goes by these too (#980).
    pub(in crate::links) fn follow_names(&self, gid: &str, files: &[TorrentFile]) {
        let mut any = false;
        let mut b = self.book();
        for (f, asked) in files.iter().filter_map(|f| Some((f, f.asked.as_ref()?.to_string_lossy()))) {
            let id = file_id(gid, f.index);
            for i in b.submissions.iter_mut().flat_map(|s| &mut s.items).filter(|i| i.id == id && same_place(&i.at, &asked)) {
                (i.at, any) = (f.place.to_string_lossy().into_owned(), true);
            }
        }
        drop(b);
        if any {
            let _ = self.save();
        }
    }

    /// A submission has this file of a download.
    pub(in crate::links) fn claims(&self, gid: &str, index: usize) -> bool {
        self.book().others(&file_id(gid, index), "").0
    }

    /// A submission has this file and does not have all of it yet.
    pub(in crate::links) fn waits_for(&self, gid: &str, index: usize) -> bool {
        let id = file_id(gid, index);
        self.book().submissions.iter().flat_map(|s| &s.items).any(|i| i.open() && (i.id == id || i.id == gid && i.file == 0))
    }

    /// The download `gid` joins another one, which has these files elsewhere: who has them here gets copies at the places they have here.
    /// `only`: it is the only file, which a submission can have under the id of the download.
    pub(in crate::links) fn want_copies(&self, gid: &str, files: &[(usize, PathBuf)], only: bool) {
        if files.is_empty() {
            return;
        }
        let mut b = self.book();
        for (index, place) in files {
            let id = file_id(gid, *index);
            for i in b.submissions.iter_mut().flat_map(|s| &mut s.items) {
                if only && i.id == gid && i.file == 0 && !i.alone {
                    i.id.clone_from(&id);
                }
                if i.id == id && i.at.is_empty() {
                    i.at = place.to_string_lossy().replace('/', "\\");
                }
            }
        }
        drop(b);
        let _ = self.save();
    }
}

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

    /// The numbers of these files that nobody else wants to go on: no other submission, and not the owner.
    async fn only_here(&self, id: &str, gid: &str, files: &Of) -> Result<Vec<usize>, String> {
        self.his_lists(gid).await?;
        let there = self.torrent_files(gid).await?;
        let his = |n: usize| there.iter().any(|f| f.index == n && f.own);
        let b = self.programs.book();
        Ok(files.iter().map(|(_, n, _)| *n).filter(|n| !his(*n) && !b.others(&file_id(gid, *n), id).1).collect())
    }

    async fn pause_part(&self, id: &str, gid: &str, files: &Of) -> Result<(), String> {
        let alone = !self.programs.book().shares_gid(gid, id);
        if alone {
            // A choice that is still open would start it again.
            self.hold_choices(Some(gid)).await?;
        }
        let stop = self.only_here(id, gid, files).await?;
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
            // One that had ended goes on under another id.
            let mut gid = gid.to_string();
            if !failed.is_empty() {
                gid = self.want_files(&gid, &failed).await?.gid;
            }
            let gid = &self.pause_or_go_on(&gid, &numbers, false).await?;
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
        let free = match self.let_go_numbers(id, gid, &numbers, delete).await {
            Ok(free) => free,
            Err(e) => {
                // What left the download all the same was only not deleted, and says so.
                if let Ok(there) = self.torrent_files(gid).await {
                    let mut b = self.programs.book();
                    for (at, ..) in files.iter().filter(|(_, n, _)| !there.iter().any(|f| f.index == *n)) {
                        b.mark(id, *at, |i| (i.state, i.error) = (State::Cancelled, e.clone()));
                    }
                }
                return Err(e);
            }
        };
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
        self.his_lists(gid).await?;
        let there = self.torrent_files(gid).await?;
        let (free, stop, waited) = {
            let b = self.programs.book();
            let others = |n: usize| b.others(&file_id(gid, n), id);
            let his = |n: &usize| there.iter().any(|f| f.index == *n && f.own);
            let (mine, rest): (Vec<usize>, Vec<usize>) = files.iter().copied().filter(|n| !his(n)).partition(|n| !others(*n).0);
            let waited = b.submissions.iter().any(|s| s.id != id && s.items.iter().any(|i| gid_of(&i.id) == gid && s.row_for_all(i)));
            (mine, rest.into_iter().filter(|n| !others(*n).1).collect::<Vec<_>>(), waited)
        };
        self.leave_places(id, gid, files, &free)?;
        // Its last file would take the download along, from which somebody still waits to choose.
        let back = if waited && there.iter().all(|f| free.contains(&f.index)) { self.back_to_the_choice(id, gid, delete).await? } else { None };
        // Who is left has paused these.
        if !stop.is_empty() {
            self.pause_files(gid, &stop, true).await?;
        }
        let went = match back {
            Some(went) => went,
            None if free.is_empty() => Vec::new(),
            None => self.let_go_for(Some(id), gid, &free, delete).await?,
        };
        // Somebody asked for the rest meanwhile and goes on with it.
        if went.len() < free.len() {
            self.leave_places(id, gid, files, &went)?;
        }
        Ok(went)
    }

    /// Files that others go on with: what this submission alone wanted at a place of its own is not copied there any more.
    fn leave_places(&self, id: &str, gid: &str, files: &[usize], free: &[usize]) -> Result<(), String> {
        let mine: Vec<Item> = {
            let b = self.programs.book();
            let left = |i: &&Item| i.state != State::Cancelled && index_of(&i.id).is_some_and(|n| gid_of(&i.id) == gid && files.contains(&n) && !free.contains(&n));
            b.submissions.iter().filter(|s| s.id == id).flat_map(|s| &s.items).filter(left).cloned().collect()
        };
        mine.iter().try_for_each(|i| self.leave_place(id, i))
    }

    /// The copy for this submission is not wanted any more, unless another one wants it at the same place. A place of the owner and
    /// the file itself stay.
    fn leave_place(&self, id: &str, i: &Item) -> Result<(), String> {
        if i.at.is_empty() || self.programs.book().place_of_others(i, id) {
            return Ok(());
        }
        self.forget_copy(&i.id, &i.at)?;
        let (gid, index) = (gid_of(&i.id), index_of(&i.id).unwrap_or(ALONE));
        if self.copies_of(gid, index).iter().any(|p| !p.done && same_place(&p.asked.to_string_lossy(), &i.at)) {
            self.withdraw_place(gid, index, Path::new(&i.at))?;
        }
        Ok(())
    }

    /// The last files of a torrent go, and somebody still has to choose from it: it waits for that choice again, without them. None of them
    /// starts with a Resume, and what is chosen next does not come on top of them. Gives the files that went. None, with nothing changed: the
    /// owner or another submission wants one by now (#983).
    async fn back_to_the_choice(&self, id: &str, gid: &str, delete: bool) -> Result<Option<Vec<usize>>, String> {
        let turn = self.torrents.turn.lock().await;
        let files = self.torrent_files(gid).await?;
        let mut went: Vec<usize> = files.iter().map(|f| f.index).collect();
        if self.free_now(id, gid, &went).await?.len() < went.len() {
            return Ok(None);
        }
        let d = self.rpc.tell_status(gid).await.map_err(|_| GONE)?;
        let live = matches!(d["status"].as_str(), Some("active" | "waiting" | "paused"));
        let these: Vec<&TorrentFile> = files.iter().collect();
        let proof = if delete { self.evidence(gid, &these).await } else { Default::default() };
        if live {
            if d["status"] != "paused" {
                self.engine_does("aria2.pause", gid).await?;
            }
            self.mark_waiting(gid).await.map_err(waiting::said)?;
        }
        self.keep_torrent(gid, d["infoHash"].as_str().unwrap_or(""), |t| {
            t.copies.retain(|c| c.made);
            t.cleared.clear();
            // The engine changes nothing of one that has ended.
            if !live {
                t.gone.extend(files.iter().map(|f| f.index));
            }
        })?;
        let _ = self.rpc.save_session().await;
        if delete {
            let again = self.delete_when_written(gid, these, &proof, turn).await?;
            went.retain(|n| !again.contains(n));
        }
        Ok(Some(went))
    }

    /// After files of a shared download were asked for: they run although another submission paused them, or they wait when this one is paused
    /// and nobody else wants them, the owner included.
    pub(super) async fn run_or_stop(&self, id: &str, gid: &str, files: &[usize], stop: bool) -> Result<(), String> {
        let his: HashSet<usize> = if stop { self.torrent_files(gid).await?.into_iter().filter(|f| f.own || f.state == "complete").map(|f| f.index).collect() } else { HashSet::new() };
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
        if !i.open() {
            return None;
        }
        let ((there, runs), chooses) = {
            let b = self.programs.book();
            (b.others(&i.id, id), b.submissions.iter().any(|s| s.id == id && s.waits_for_choice(i)))
        };
        // The owner goes on with it as another submission does.
        let (there, runs) = (there || i.shared, runs || i.shared);
        if action == "cancel" {
            return self.let_go_alone(id, at, i).await;
        }
        if chooses && action != "pause" || !there && !i.paused && !(i.state == State::Failed && !i.at.is_empty()) {
            return None;
        }
        let r = match action {
            "pause" if runs => Ok(()),
            "pause" => self.pause_once(&i.id, true).await,
            "resume" if i.state == State::Open => self.pause_once(&i.id, false).await,
            "resume" => return self.copy_again(id, at, i),
            _ => return None,
        };
        if r.is_ok() {
            self.programs.book().mark(id, at, |i| (i.paused, i.paused_at) = (action == "pause", Some(Instant::now())));
        }
        Some(r)
    }

    /// A submission gives up a file that TorBox gives by itself. None: it is taken off the list, or left to the others, as any download is.
    async fn let_go_alone(&self, id: &str, at: usize, i: &Item) -> Option<Result<(), String>> {
        if let Err(e) = self.leave_place(id, i) {
            return Some(Err(e));
        }
        let (there, runs, unchosen) = {
            let b = self.programs.book();
            let (there, runs) = b.others(&i.id, id);
            (there || i.shared, runs || i.shared, b.unchosen_by_another(&i.id, id))
        };
        // It is fetched already, and only the copy was still to come.
        if !there && !unchosen && !i.at.is_empty() && matches!(self.finished.file(&i.id), Ok(Some(_))) {
            self.programs.cancelled(id, at, &i.id);
            return Some(Ok(()));
        }
        // Who is left has paused it, or has not chosen it yet.
        if !runs && (there || unchosen) && let Err(e) = self.pause_once(&i.id, true).await {
            return Some(Err(e));
        }
        None
    }

    /// A choice leaves a file out that TorBox gives by itself. False: nobody else has it.
    pub(super) async fn left_to_others(&self, id: &str, at: usize, i: &Item) -> Result<bool, String> {
        match self.let_go_alone(id, at, i).await {
            Some(done) => done.map(|()| true),
            None => Ok(self.programs.uses(&i.id, id)),
        }
    }

    /// The copy that failed is made once more. None: it was the download that failed.
    fn copy_again(&self, id: &str, at: usize, i: &Item) -> Option<Result<(), String>> {
        let failed = |p: &Placed| p.error.is_some() && same_place(&p.asked.to_string_lossy(), &i.at);
        if !self.copies_of(&i.id, ALONE).iter().any(failed) {
            return None;
        }
        let r = self.copy_to(&i.id, &i.at);
        if r.is_ok() {
            self.programs.book().mark(id, at, |i| {
                (i.state, i.paused, i.paused_at) = (State::Open, false, None);
                i.error.clear();
            });
        }
        Some(r)
    }

    async fn pause_once(&self, id: &str, paused: bool) -> Result<(), String> {
        if waiting::in_engine(id) && (self.rpc.tell_status(id).await?["status"] == "paused") == paused {
            return Ok(());
        }
        self.pause_one(id, paused).await
    }

    /// What became of the copies that submissions want at places of their own, by the download, each with the number of its file.
    pub(super) fn copies_for(&self, only: Option<&str>) -> HashMap<String, Vec<(usize, Placed)>> {
        let due: HashSet<(String, usize)> = {
            let b = self.programs.book();
            let due = |i: &&Item| i.open() && !i.at.is_empty() && waiting::in_engine(&i.id);
            b.submissions.iter().filter(|s| only.is_none_or(|o| s.id == o)).flat_map(|s| &s.items).filter(due).map(|i| (gid_of(&i.id).to_string(), index_of(&i.id).unwrap_or(ALONE))).collect()
        };
        let mut copies: HashMap<String, Vec<(usize, Placed)>> = HashMap::new();
        for (gid, index) in due {
            let of = self.copies_of(&gid, index);
            copies.entry(gid).or_default().extend(of.into_iter().map(|p| (index, p)));
        }
        copies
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
