//! Which way a torrent or a magnet of a submission goes (docs/DOWNLOADS-PARITY.md, Contract 3 and 4): through TorBox it is a job, and what
//! becomes of the job is written down with it. When TorBox cannot be reached it starts here only if the submission may do that.

use super::choices::NOT_CHOSEN;
use super::joined::NONE_OF_THEM;
use super::lists::{Hand, Part};
use super::waiting::in_engine;
use super::*;
use crate::links::torbox::chosen_numbers;
use crate::links::{Asked, Job, Parted, Work};

/// How a job stands with the submission it belongs to.
pub(in crate::links) enum Stands {
    /// It is being written down this moment.
    Wait,
    Own,
    /// It was on its way into the engine when something came between.
    Here,
    /// The submission has the engine's download in its place already, or no longer wants it.
    Gone,
}

pub(super) fn whose(mark: &str) -> Option<(&str, usize)> {
    let (id, part) = mark.rsplit_once(':')?;
    Some((id, part.parse().ok()?))
}

impl Book {
    fn marked(&mut self, mark: &str) -> Option<(&mut Part, Vec<&mut Item>)> {
        let (id, part) = whose(mark)?;
        self.part(id, part)
    }

    fn stands(&mut self, mark: &str, job: &str) -> Stands {
        if self.adding.is_some() {
            return Stands::Wait;
        }
        let Some((p, items)) = self.marked(mark) else { return Stands::Own };
        if p.hand == Hand::Asked {
            return Stands::Here;
        }
        let mine = |i: &&mut Item| i.id == job && matches!(i.state, State::Open | State::Failed) || i.id.is_empty() && i.state == State::Uncertain;
        if items.iter().any(mine) { Stands::Own } else { Stands::Gone }
    }

    /// A cut between the job and its number in the submission: the job names the submission itself. True when something changed.
    fn claim(&mut self, mark: &str, job: &str) -> bool {
        if let Some((_, items)) = self.marked(mark) {
            let lost: Vec<_> = items.into_iter().filter(|i| i.id.is_empty() && i.state == State::Uncertain).collect();
            let any = !lost.is_empty();
            for i in lost {
                (i.id, i.state) = (job.into(), State::Open);
                i.error.clear();
            }
            return any;
        }
        // Plain submission: no parts, mark index is the item index.
        if let Some((id, idx)) = whose(mark) {
            if let Some(i) = self.submissions.iter_mut().find(|s| s.id == id && s.parts.is_empty()).and_then(|s| s.items.get_mut(idx)) {
                if i.id.is_empty() && i.state == State::Uncertain {
                    (i.id, i.state) = (job.into(), State::Open);
                    i.error.clear();
                    return true;
                }
            }
        }
        false
    }

    /// A job of TorBox became one download for each of its files.
    pub(super) fn parted(&mut self, p: &Parted) {
        let several = p.files.len() > 1 || p.choose;
        let apply = |submissions: &mut Vec<Submission>| {
            let mut matched = false;
            for s in submissions.iter_mut() {
                let Some(first) = s.items.iter().position(|i| i.id == p.from && matches!(i.state, State::Open | State::Failed)) else { continue };
                matched = true;
                if s.items[first].file > 0 {
                    for i in s.items.iter_mut().filter(|i| i.id == p.from) {
                        match p.files.iter().find(|f| f.wanted == i.name) {
                            Some(f) => (i.id, i.state, i.size, i.alone, i.torbox, i.inside, i.at) = (f.id.clone(), State::Open, f.size, true, Some(true), i.name.clone(), f.at.clone()),
                            None => (i.state, i.error) = (State::Failed, "TorBox does not have this file".into()),
                        }
                    }
                    continue;
                }
                // Its files were not known before: the first takes the row that is there, the others follow at the end.
                let one = s.items[first].clone();
                let mut given = s.given();
                // The numbers that a magnet names are those of its files; a link to a page is no torrent.
                let exact = s.parts.get(one.part).is_some_and(|p| p.torrent_select.is_some());
                let named = s.parts.get(one.part).map(|p| p.wanted.clone()).unwrap_or_default();
                let torrent = one.url.starts_with("magnet:");
                for (n, f) in p.files.iter().enumerate() {
                    let file = named.get(n).copied().unwrap_or(if several || exact { n + 1 } else { 0 });
                    let inside = if torrent { f.shown.clone() } else { String::new() };
                    let i = Item { id: f.id.clone(), name: f.shown.clone(), size: f.size, state: State::Open, error: String::new(), file, alone: file > 0, torbox: Some(true), inside, at: f.at.clone(), missing: None, ..one.clone() };
                    s.put((n == 0).then_some(first), i, &mut given);
                }
                if let Some(part) = s.parts.get_mut(one.part) {
                    part.names = false;
                    if part.torrent_select.is_some() {
                        (part.choose, part.later) = (false, false);
                    }
                }
            }
            matched
        };
        if apply(&mut self.submissions) {
            return;
        }
        if self.adding.is_none() {
            if let Some(mark) = &p.mark {
                if self.claim(mark, &p.from) && apply(&mut self.submissions) {
                    return;
                }
            }
        }
        if self.adding.is_some() {
            self.pending_parted.push(p.clone());
        }
    }

    pub(super) fn replay_parted(&mut self, id: &str, parted: &[Parted], moves: &[(String, String)], now: &mut HashSet<String>) {
        for p in parted {
            self.parted(p);
        }
        if parted.is_empty() || moves.is_empty() {
            return;
        }
        if let Some(s) = self.submissions.iter_mut().find(|s| s.id == id) {
            for i in &mut s.items {
                i.id = moves.iter().fold(i.id.clone(), |at, (old, new)| if *old == at { new.clone() } else { at });
                now.insert(i.id.clone());
            }
        }
    }

    /// The files of a magnet are known: each gets a row of its own.
    fn name(&mut self, id: &str, part: usize, files: &[(usize, String, u64)]) {
        let Some(s) = self.submissions.iter_mut().find(|s| s.id == id) else { return };
        let Some(first) = s.items.iter().position(|i| i.part == part) else { return };
        let one = s.items[first].clone();
        let mut given = s.given();
        for (at, (number, name, size)) in files.iter().enumerate() {
            let i = Item { name: name.clone(), size: *size, file: *number, path: String::new(), done: 0, ..one.clone() };
            s.put((at == 0).then_some(first), i, &mut given);
        }
        if let Some(p) = s.parts.get_mut(part) {
            p.names = false;
        }
    }

    /// The links whose files are not known yet, with the download that finds them.
    fn unnamed(&self) -> Vec<(String, usize, String)> {
        let of = |s: &Submission, n: usize| s.items.iter().find(|i| i.part == n && i.state == State::Open && !i.id.is_empty() && !i.id.starts_with("job-")).map(|i| (s.id.clone(), n, gid_of(&i.id).to_string()));
        self.submissions.iter().flat_map(|s| s.parts.iter().enumerate().filter(|(_, p)| (p.names || p.started) && p.hand == Hand::Done).filter_map(move |(n, _)| of(s, n))).collect()
    }
}

/// The files a torrent's row names, by their place inside the torrent; none while its description is not there.
pub(super) fn named(d: &Value) -> Vec<(usize, String, u64)> {
    if !waiting::described(d) {
        return Vec::new();
    }
    let dir = PathBuf::from(d["dir"].as_str().unwrap_or(""));
    let root = d["bittorrent"]["info"]["name"].as_str().unwrap_or("");
    // One that lies at a place of its own is known by its number only.
    let told: HashMap<&str, &str> = d["pathweftFiles"]["selected"].as_array().into_iter().flatten().filter_map(|f| Some((f["index"].as_str()?, f["name"].as_str().filter(|n| !n.is_empty())?))).collect();
    full::inside(d).into_iter().enumerate().map(|(at, f)| {
        if let Some(name) = d["files"][at]["torrentPath"].as_str() {
            return (f.index, name.to_owned(), f.size);
        }
        if let Some(name) = told.get(f.index.to_string().as_str()) {
            return (f.index, name.replace('\\', "/"), f.size);
        }
        let path = Path::new(&f.path);
        let inside = path.strip_prefix(&dir).unwrap_or(path);
        // A torrent of one file is that file; one of several has a folder of its name.
        let inside = inside.strip_prefix(root).ok().filter(|p| !p.as_os_str().is_empty()).unwrap_or(inside);
        (f.index, inside.to_string_lossy().replace('\\', "/"), f.size)
    }).collect()
}

impl Links {
    /// Exact intent is stored twice. Do not interpret an orphan or a stale pair as an unrestricted job.
    pub(in crate::links) fn torrent_intent_agrees(&self, a: &Asked, job: &str) -> bool {
        let mut b = self.programs.book();
        let Some((p, items)) = b.marked(&a.mark) else { return a.torrent_select.is_none() };
        p.torrent_select == a.torrent_select && a.torrent_select.as_ref().is_none_or(|selector| {
            !a.choose && a.upload == p.exact_upload && selector.valid() && items.iter().any(|i| i.id == job && matches!(i.state, State::Open | State::Failed))
        })
    }

    pub(in crate::links) fn torrent_select(&self, a: &Asked) -> Option<crate::links::TorrentSelect> {
        a.torrent_select.clone()
    }

    pub(in crate::links) fn stands(&self, a: &Asked, job: &str) -> Stands {
        self.programs.book().stands(&a.mark, job)
    }

    /// Jobs whose number a cut kept out of the submission.
    pub(in crate::links) fn claim_jobs(&self) {
        let s = self.store();
        let mut b = self.programs.book();
        let mut changed = false;
        for j in s.jobs.iter().chain(s.through.rows(&s.jobs).map(|(j, _)| j)) {
            if let Some(a) = &j.asked {
                let agreement = match b.marked(&a.mark) {
                    Some((p, _)) => p.torrent_select == a.torrent_select && a.torrent_select.as_ref().is_none_or(|s| s.valid() && !a.choose && a.upload == p.exact_upload),
                    None => a.torrent_select.is_none(),
                };
                if agreement { changed |= b.claim(&a.mark, &j.id); }
            }
        }
        drop(b);
        if changed {
            let _ = self.programs.save();
        }
    }

    pub(super) fn has_job(&self, id: &str, part: usize) -> bool {
        let mark = lists::mark(id, part);
        let s = self.store();
        s.jobs.iter().chain(s.through.rows(&s.jobs).map(|(j, _)| j)).any(|j| j.asked.as_ref().is_some_and(|a| a.mark == mark))
    }

    /// PROG-15: a magnet's files get their rows as soon as the engine has its description.
    pub(super) async fn name_files(&self) {
        let open = self.programs.book().unnamed();
        if open.is_empty() {
            return;
        }
        let Ok(all) = self.everything().await else { return };
        let mut changed = false;
        for (id, part, gid) in open {
            let Some(d) = all.iter().find(|d| d["gid"] == gid.as_str()) else { continue };
            if !waiting::described(d) {
                continue;
            }
            if self.programs.book().part(&id, part).is_some_and(|(p, _)| p.later) {
                self.choose_late(&id, part, &gid).await;
                continue;
            }
            // CHO-5: one that waits for a choice keeps its one row.
            let (rows, new) = self.programs.book().described(&id, part, &gid, d);
            changed |= new;
            if !rows {
                continue;
            }
            let mut row = d.clone();
            if !row["files"].is_array() {
                match self.rpc.call("aria2.getFiles", vec![json!(gid)]).await {
                    Ok(files) => row["files"] = files,
                    Err(_) => continue,
                }
            }
            let mut files = named(&row);
            if !files.is_empty() {
                // Not written down, they have no names yet, and the next round goes on.
                drop(self.programs.commit(|b| {
                    let mut missing = b.part(&id, part).map(|(p, _)| p.wanted.clone()).unwrap_or_default();
                    if !missing.is_empty() {
                        files.retain(|(n, ..)| missing.contains(n));
                        missing.retain(|n| files.iter().all(|(file, ..)| file != n));
                    }
                    if files.is_empty() {
                        b.refuse(&id, part, NONE_OF_THEM);
                    } else {
                        b.name(&id, part, &files);
                        b.no_such(&id, part, &missing);
                        b.number_files();
                    }
                    true
                }));
            }
        }
        if changed {
            let _ = self.programs.save();
        }
    }

    /// TorBox cannot be reached and the submission may start torrents here: the job goes into the engine as its own torrents do, held and
    /// marked first, with its limits and the files that were chosen. The job is taken off the list when that is written down.
    pub(in crate::links) async fn start_here(&self, job: &Job, a: &Asked) {
        let Some((id, part)) = whose(&a.mark) else { return };
        // No request of a program comes between; what the owner did to the job meanwhile counts.
        let _one = self.programs.one.lock().await;
        let Some(job) = self.store().jobs.iter().find(|j| j.id == job.id && !j.torbox_on_hold()).cloned() else { return };
        let job = &job;
        let Some(a) = &job.asked else { return };
        if !self.torrent_intent_agrees(a, &job.id) { return }
        let mut f = Found::default();
        let mut numbers = Vec::new();
        let exact = self.torrent_select(a).is_some();
        match &job.work {
            Work::Magnet { link } => (f.kind, f.url) = (Kind::Magnet, link.clone()),
            Work::Torrent { path } => {
                let Ok(bytes) = std::fs::read(path) else {
                    self.edit(&job.id, |j| j.fail("The kept torrent file is gone"));
                    return;
                };
                if !exact {
                    let Some(chosen) = chosen_numbers(job, &bytes) else {
                        self.edit(&job.id, |j| j.fail("A chosen file is not in the torrent"));
                        return;
                    };
                    numbers = chosen;
                }
                f.kind = Kind::Torrent(bytes);
            }
            _ => return,
        }
        let mark = lists::mark(id, part);
        // #866: persist local-handoff intent (Hand::Asked) before the fallible engine list read so a
        // transient RPC failure still leaves the job eligible for local reconciliation instead of TorBox.
        let given = {
            let mut b = self.programs.book();
            let Some((p, items)) = b.marked(&a.mark) else { return };
            let given = p.hand == Hand::Asked && p.here;
            (p.hand, p.here, p.released, p.paused, p.first) = (Hand::Asked, given, false, job.paused, job.start == "next");
            p.names = exact || matches!(job.work, Work::Magnet { .. }) && items.iter().all(|i| i.file == 0);
            if exact {
                (p.choose, p.later) = (true, true);
                for i in items { i.file = 0; }
            }
            given
        };
        if self.programs.save().is_err() {
            return;
        }
        let there = {
            let Ok(all) = self.everything().await else { return };
            all.iter().any(|d| d["pathweftMark"].as_str() == Some(&mark))
        };
        {
            let mut b = self.programs.book();
            let Some((p, _)) = b.marked(&a.mark) else { return };
            p.here = true;
        }
        if self.programs.save().is_err() {
            return;
        }
        if there || given {
            self.let_in(id, part, false).await;
        } else {
            let plan = Plan { plain: job.plain, options: job.options.clone(), start: job.start.clone(), choose: a.choose || exact, ..Default::default() };
            self.give_list(id, part, &f, &numbers, &job.dir, &plan, true).await;
        }
        let (hand, refused, own) = {
            let mut b = self.programs.book();
            let Some((p, items)) = b.marked(&a.mark) else { return };
            (p.hand, items.iter().find(|i| i.id == job.id && i.state == State::Failed).map(|i| i.error.clone()), !p.joined)
        };
        if let Some(error) = refused {
            self.edit(&job.id, |j| j.fail(error));
        } else if hand != Hand::Asked && self.drop_job(job) && !job.paused {
            // It was paused while the engine took it.
            let rows: Vec<(usize, Item)> = self.programs.book().submissions.iter().filter(|s| s.id == id).flat_map(|s| s.items.iter().cloned().enumerate()).filter(|(_, i)| i.part == part && in_engine(&i.id)).collect();
            if own {
                for gid in rows.iter().map(|(_, i)| gid_of(&i.id)).collect::<HashSet<_>>() {
                    let _ = self.engine_does("aria2.pause", gid).await;
                }
            } else {
                // Others go on with their files.
                self.change_parts(id, "pause", false, rows.iter().map(|(at, i)| (*at, i)).collect()).await;
                let _ = self.programs.commit(|b| b.part(id, part).map(|(p, _)| p.paused = true).is_some()).is_ok();
            }
        }
        let _ = self.save();
    }

    /// What was done to it is written down elsewhere; its kept torrent file goes too. Tells whether it was paused at the end.
    pub(in crate::links) fn drop_job(&self, job: &Job) -> bool {
        let mut paused = false;
        let mut s = self.store();
        // Others who waited for the same torrent at TorBox go on by themselves.
        s.no_longer_first(&job.id);
        s.jobs.retain(|j| {
            paused |= j.id == job.id && j.paused;
            j.id != job.id
        });
        drop(s);
        if let Work::Torrent { path } = &job.work {
            let _ = std::fs::remove_file(path);
        }
        paused
    }

    /// PROG-15, PROG-19: which files of a link are fetched, by its source and the numbers inside it. All is checked before anything changes.
    pub async fn program_take(&self, id: &str, takes: &[(String, Vec<usize>)]) -> Result<Value, String> {
        let _one = self.programs.one.lock().await;
        self.settle_choices().await;
        self.look_at(Some(id), true).await?;
        let Some(s) = self.programs.book().submissions.iter().find(|s| s.id == id).cloned() else {
            return Ok(refused("unknown_submission", "Pathweft has no such submission."));
        };
        let mut all = Vec::new();
        for (source, files) in takes {
            let Some(part) = s.parts.iter().position(|p| p.source == *source) else { return Ok(refused("not_in_list", "The submission has no link of that source.")) };
            if files.is_empty() {
                return Ok(refused("nothing_chosen", "Choose at least one file."));
            }
            if s.parts[part].selection_failed {
                return Ok(refused("bad_selection", "The initial exact selection failed; submit another request to change it."));
            }
            if s.parts[part].choose && s.parts[part].torrent_select.is_some() {
                return Ok(refused("not_ready", "Pathweft is verifying the requested torrent member."));
            }
            if s.parts[part].names || s.parts[part].hand != Hand::Done {
                return Ok(refused("not_ready", "Its files are not known yet; ask for the state again."));
            }
            let items: Vec<&Item> = s.items.iter().filter(|i| i.part == part).collect();
            // One torrent in the engine has all of its files, also those that were not taken before.
            let whole = items.first().filter(|f| (f.file > 0 || s.holds_place(f)) && !f.alone && !f.id.is_empty() && !f.id.starts_with("job-") && f.place.is_empty()).map(|f| gid_of(&f.id).to_string());
            let whole = match whole {
                Some(gid) => Some((self.rpc.tell_status(&gid).await?, gid)),
                None => None,
            };
            let there: HashSet<usize> = match &whole {
                Some((d, _)) => named(d).into_iter().map(|(n, ..)| n).collect(),
                None => items.iter().filter(|i| i.file > 0 && !matches!(i.state, State::Cancelled)).map(|i| i.file).collect(),
            };
            if there.is_empty() && whole.is_some() {
                return Ok(refused("not_ready", "Its files are not known yet; ask for the state again."));
            }
            if let Some(n) = files.iter().find(|n| !there.contains(n)) {
                return Ok(refused("not_in_list", &format!("There is no file {n} to choose.")));
            }
            all.push((part, files, whole));
        }
        let mut errors = Vec::new();
        for (part, files, whole) in all {
            // One that was to be added paused stays so until it is resumed.
            let held = s.parts[part].choose && !s.parts[part].paused;
            let done = match &whole {
                Some((d, gid)) => {
                    let choice = self.programs.book().choice(gid, d, files, Some(id)).and_start(held);
                    self.choose(choice).await
                }
                None => {
                    // The choice before this one can have taken rows out.
                    let now = self.programs.book().submissions.iter().find(|s| s.id == id).cloned();
                    self.choose_among(now.as_ref().unwrap_or(&s), part, files, held).await
                }
            };
            if let Err(message) = done {
                errors.push(json!({ "source": s.parts[part].source, "message": message }));
            }
        }
        let mut now = self.after_change(id).await?;
        now["errors"] = json!(errors);
        Ok(now)
    }

    /// Each file is a download of its own, or all are one job of TorBox that has not become its files yet.
    async fn choose_among(&self, s: &Submission, part: usize, files: &[usize], held: bool) -> Result<(), String> {
        let items: Vec<(usize, &Item)> = s.items.iter().enumerate().filter(|(_, i)| i.part == part && !i.id.is_empty() && matches!(i.state, State::Open | State::Failed)).collect();
        let (wanted, left): (Vec<_>, Vec<_>) = items.into_iter().partition(|(_, i)| files.contains(&i.file));
        if let Some((_, job)) = wanted.first().filter(|(_, w)| w.id.starts_with("job-") && !w.alone) {
            let names: Vec<String> = wanted.iter().map(|(_, i)| i.name.clone()).collect();
            let mut store = self.store();
            let Some(j) = store.jobs.iter_mut().find(|j| j.id == job.id) else { return Err("Its files are being taken over this moment; try again".into()) };
            j.selected_paths = names;
            if let Some(a) = &mut j.asked {
                a.choose = false;
            }
            drop(store);
            self.save()?;
        } else {
            let mut gone = HashSet::new();
            for (at, i) in left {
                if i.alone && self.left_to_others(&s.id, at, i).await? {
                    continue;
                }
                let stays = wanted.iter().any(|(_, w)| w.id == i.id);
                // Several files that all go can be one download: it is taken away once.
                if stays || gone.insert(i.id.as_str()) {
                    self.cancel_file(&s.id, at, i, stays).await?;
                }
            }
            // What another request has fetched to its own folder is copied from there.
            for (_, i) in wanted.iter().filter(|(_, i)| i.alone && !i.at.is_empty()) {
                self.copy_to(&i.id, &i.at)?;
            }
            // Several of its files can be one download.
            let on: HashSet<&str> = wanted.iter().filter(|_| held).map(|(_, i)| gid_of(&i.id)).collect();
            for gid in on {
                self.go_on(gid).await?;
            }
            // Added paused, the chosen ones stay so, and no longer for the choice.
            let off: HashSet<&str> = wanted.iter().filter(|(_, i)| !held && in_engine(&i.id)).map(|(_, i)| gid_of(&i.id)).collect();
            for gid in off {
                self.waits_no_more(gid).await??;
            }
            self.rpc.save_session().await.map_err(|_| "The downloads service could not write its list; choose the files again")?;
        }
        self.programs.book().chosen(&s.id, part, files);
        self.programs.save().map_err(|_| "Pathweft could not write its files".into())
    }
}

impl Book {
    /// It runs because the program said so: a choice made later does not find it paused on purpose.
    pub(super) fn resumed(&mut self, id: &str, at: usize) {
        let Some(s) = self.submissions.iter_mut().find(|s| s.id == id) else { return };
        let Some(part) = s.items.get(at).map(|i| i.part) else { return };
        if let Some(p) = s.parts.get_mut(part) {
            p.paused = false;
        }
    }

    /// The program paused it before it was let go, or before its files were chosen: neither starts it now.
    pub(super) fn paused(&mut self, id: &str, at: usize) {
        let Some(s) = self.submissions.iter_mut().find(|s| s.id == id) else { return };
        let Some(part) = s.items.get(at).map(|i| i.part) else { return };
        if let Some(p) = s.parts.get_mut(part).filter(|p| p.hand != Hand::Done || p.choose) {
            p.paused = true;
        }
    }

    /// Writes down which files of a link are fetched, when each is a download or all are one job.
    fn chosen(&mut self, id: &str, part: usize, files: &[usize]) {
        let Some(s) = self.submissions.iter_mut().find(|s| s.id == id) else { return };
        for i in s.items.iter_mut().filter(|i| i.part == part && !files.contains(&i.file) && i.state != State::Complete) {
            (i.state, i.error) = (State::Cancelled, NOT_CHOSEN.into());
        }
        if let Some(p) = s.parts.get_mut(part) {
            p.choose = false;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::super::super::replacement::tests::{mock_rpc, test_links};
    use super::*;
    use crate::links::PartedFile;
    use crate::torbox::TorBoxError;

    fn item(file: usize, name: &str) -> Item {
        Item { file, name: name.into(), size: 4, ..Item::of(&Found::default()) }
    }

    /// A submission of one link with these files, whose number in the list is still open.
    fn book(items: Vec<Item>, part: Part) -> Book {
        let mut b = Book::default();
        let o = Order { program: "p1".into(), name: "Example".into(), key: "k".into(), fingerprint: "f".into(), folder: "D:/Out".into() };
        b.begin_with(o, items, vec![part]);
        b.submissions[0].id = "sub-x".into();
        b.adding = None;
        b
    }

    fn file(id: &str, wanted: &str, shown: &str) -> PartedFile {
        PartedFile { id: id.into(), wanted: wanted.into(), shown: shown.into(), size: 9, at: String::new() }
    }

    #[test]
    fn a_saved_row_has_no_address_that_opens_its_file() {
        let mut f = Found::default();
        f.url = "https://files.example/f.zip?sig=SECRET".into();
        let b = book(vec![Item::of(&f)], Part { source: "s".into(), ..Default::default() });
        assert!(!serde_json::to_string(&b).unwrap().contains("SECRET"));
        assert_eq!(b.view(&b.submissions[0], &HashMap::new())["files"][0]["url"], "https://files.example/f.zip");
    }

    fn rows(b: &Book) -> Vec<(&str, &str, usize, State)> {
        b.submissions[0].items.iter().map(|i| (i.id.as_str(), i.name.as_str(), i.file, i.state)).collect()
    }

    #[test]
    fn a_cut_leaves_a_job_with_its_submission() {
        let mut b = book(vec![item(0, "m")], Part { names: true, ..Default::default() });
        assert!(matches!(b.stands("sub-x:0", "job-1"), Stands::Own));
        assert!(b.claim("sub-x:0", "job-1") && !b.claim("sub-x:0", "job-1"));
        assert_eq!(rows(&b), [("job-1", "m", 0, State::Open)]);
        assert!(matches!(b.stands("sub-x:0", "job-1"), Stands::Own) && matches!(b.stands("sub-x:0", "job-2"), Stands::Gone));
        b.submissions[0].parts[0].hand = Hand::Asked;
        assert!(matches!(b.stands("sub-x:0", "job-1"), Stands::Here));
        b.adding = Some("sub-y".into());
        assert!(matches!(b.stands("sub-x:0", "job-1"), Stands::Wait));
    }

    #[test]
    fn a_job_becomes_its_files() {
        // The files were not known: each gets a row, once.
        let mut b = book(vec![item(0, "m")], Part { names: true, choose: true, ..Default::default() });
        b.claim("sub-x:0", "job-1");
        let p = Parted { from: "job-1".into(), mark: None, choose: true, files: vec![file("job-a", "", "a.bin"), file("job-b", "", "sub/b.bin")] };
        b.parted(&p);
        b.parted(&p);
        assert_eq!(rows(&b), [("job-a", "a.bin", 1, State::Open), ("job-b", "sub/b.bin", 2, State::Open)]);
        assert!(b.submissions[0].waits_for_choice(&b.submissions[0].items[0]));

        // Chosen ones keep their numbers.
        let mut b = book(vec![item(2, "x.bin"), item(5, "sub/y.bin")], Part::default());
        b.claim("sub-x:0", "job-1");
        b.parted(&Parted { from: "job-1".into(), mark: None, choose: false, files: vec![file("job-y", "sub/y.bin", "y.bin")] });
        assert_eq!(rows(&b), [("job-1", "x.bin", 2, State::Failed), ("job-y", "sub/y.bin", 5, State::Open)]);
    }

    #[test]
    fn a_magnet_tells_its_files_when_it_knows_them() {
        let row = |total: &str| json!({ "gid": "g", "pathweftMark": "sub-x:0", "dir": "D:/Out", "totalLength": total, "bittorrent": (total != "0").then(|| json!({ "info": { "name": "Set" } })),
            "files": [{ "index": "1", "path": "D:/Out/Set/a.bin", "length": "4" }, { "index": "2", "path": "D:/Out/Set/sub/b.bin", "length": "5" }] });
        assert!(named(&row("0")).is_empty());
        let files = named(&row("9"));
        assert_eq!(files, [(1, "a.bin".to_string(), 4), (2, "sub/b.bin".to_string(), 5)]);
        let mut b = book(vec![item(0, "m")], Part { names: true, choose: true, ..Default::default() });
        b.claim("sub-x:0", "g");
        assert_eq!(b.unnamed(), [("sub-x".to_string(), 0, "g".to_string())]);
        b.name("sub-x", 0, &files);
        assert!(b.unnamed().is_empty());
        b.chosen("sub-x", 0, &[2]);
        assert_eq!(rows(&b), [("g", "a.bin", 1, State::Cancelled), ("g", "sub/b.bin", 2, State::Open)]);
        assert!(!b.submissions[0].parts[0].choose);
    }

    #[tokio::test]
    async fn without_the_right_to_upload_it_waits_for_torbox() {
        let said: Arc<Mutex<Vec<String>>> = Arc::default();
        let noted = Arc::clone(&said);
        let (l, dir) = test_links(mock_rpc(move |method, _| {
            noted.lock().unwrap().push(method.to_string());
            json!({ "jsonrpc": "2.0", "id": "pathweft", "result": if method.starts_with("aria2.tell") { json!([]) } else { json!("g") } })
        }).await);
        l.enable_test_torbox("both", &[]);
        let mut f = Found::default();
        (f.kind, f.url) = (Kind::Magnet, "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567".into());
        f.torbox = true;
        let o = Order { program: "p1".into(), name: "Example".into(), key: "k".into(), fingerprint: "f".into(), folder: dir.clone() };
        let plan = Plan { dir: Some(dir.clone()), start: "now".into(), ..Default::default() };
        let take = || vec![Take { source: "s".into(), found: f.clone(), files: Vec::new() }];
        let none = l.clone().submission_add(o.clone(), take(), plan.clone(), Routes::default(), Go::Add(None, None)).await.unwrap();
        assert_eq!(none["refused"], "needs_upload");
        let through = Routes { torbox: true, ..Default::default() };
        let told = l.clone().submission_add(o.clone(), take(), plan.clone(), through, Go::Look).await.unwrap();
        assert_eq!((&told["folders"], &told["torbox"]), (&json!([dir.clone()]), &json!(["s"])));
        let other = l.clone().submission_add(o.clone(), take(), plan.clone(), through, Go::Add(Some(vec![dir.join("other")]), None)).await.unwrap();
        assert_eq!((&other["refused"], l.store().jobs.len()), (&json!("folder_changed"), 0));
        // A number the torrent does not have, beside one that it has: nothing is left out in silence.
        let mut t = Found::default();
        (t.kind, t.torbox, t.name) = (Kind::Torrent(b"t".to_vec()), true, Some("Set".into()));
        t.files = vec![LinkFile { index: 1, path: "a.bin".into(), size: 4 }];
        let none = l.clone().submission_add(o.clone(), vec![Take { source: "s".into(), found: t, files: vec![1, 9] }], plan.clone(), through, Go::Add(None, None)).await.unwrap();
        assert_eq!((&none["refused"], l.store().jobs.len()), (&json!("not_in_list"), 0));
        // An address that is gone beside a good one: neither is added.
        let direct = |state| {
            let mut f = Found::default();
            (f.kind, f.url, f.state) = (Kind::Direct, "https://files.example/f.zip".into(), state);
            Take { source: "s".into(), found: f, files: Vec::new() }
        };
        use crate::resolver::State as Look;
        let none = l.clone().submission_add(o.clone(), vec![direct(Look::Unknown), direct(Look::Offline)], plan.clone(), through, Go::Add(None, None)).await.unwrap();
        assert_eq!((&none["refused"], l.programs.book().submissions.len()), (&json!("links_gone"), 0));
        let r = l.clone().submission_add(o, take(), plan, through, Go::Add(Some(vec![dir.clone()]), Some(vec!["s".into()]))).await.unwrap();
        assert_eq!((&r["submission"]["state"], &r["submission"]["files"][0]["torbox"]), (&json!("waiting"), &json!(true)));
        let mut job = l.store().jobs[0].clone();
        assert!(job.asked.as_ref().is_some_and(|a| !a.upload));
        job.tries = 1;
        l.not_sent(&job, TorBoxError { unreachable: true, retry: None, message: "TorBox does not answer".into() }).await;
        assert!(l.store().jobs[0].after > now() && l.store().jobs[0].note.starts_with("Waiting for TorBox"));
        assert!(said.lock().unwrap().iter().all(|m| !m.starts_with("aria2.add")));

        // Paused while TorBox was asked: neither a late refusal nor a late "ready" goes on with it.
        l.pause(None, true).unwrap();
        l.not_sent(&job, TorBoxError { unreachable: false, retry: None, message: "No".into() }).await;
        let ready = crate::torbox::Entry { id: 7, ready: true, name: "Set".into(), files: vec![crate::torbox::File { id: 1, name: "a.bin".into(), size: 4, ..Default::default() }], ..Default::default() };
        l.split(&job, crate::torbox::Section::Torrents, &ready).await;
        assert!(matches!(l.store().jobs.as_slice(), [j] if j.id == job.id && j.paused && j.step != Step::Failed));
        l.pause(None, false).unwrap();
        l.split(&job, crate::torbox::Section::Torrents, &ready).await;
        assert!(matches!(l.store().jobs.as_slice(), [j] if j.id != job.id && !j.paused));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn flat_torbox_exact_choice_survives_book_reload_and_never_takes_a_pack() {
        use crate::links::{Source, TorrentSelect};
        use crate::torbox::{Entry, File, Section};
        for (files, why, target) in [
            (vec![(0, "other", ".note", 4), (7, "wanted", ".note", 4)], None, "wanted/.note"),
            (vec![(0, "", ".note", 4), (7, "Set", ".note", 4)], None, "Set/.note"),
            (vec![(0, "other", ".note", 4)], Some("not found"), "wanted/.note"),
            (vec![(0, "wanted", ".note", 3)], Some("byte size"), "wanted/.note"),
            (vec![(0, "wanted", ".note", 4), (7, "wanted", ".note", 4)], Some("ambiguous"), "wanted/.note"),
            (vec![(0, "", "Set.zip", 4)], Some("may not start torrents"), "wanted/.note"),
            (vec![(0, "Set", ".note", 4)], Some("cannot verify the torrent-relative path"), ".note"),
        ] {
            let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
            l.enable_test_torbox("both", &[]);
            let mut f = Found::default();
            (f.kind, f.url) = (Kind::Magnet, "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567".into());
            let o = Order { program: "p1".into(), name: "Example".into(), key: "k".into(), fingerprint: "f".into(), folder: dir.clone() };
            let plan = Plan { dir: Some(dir.clone()), start: "now".into(), torrent_select: Some(TorrentSelect { path: target.into(), size: Some(4) }), ..Default::default() };
            let takes = || vec![Take { source: "s".into(), found: f.clone(), files: Vec::new() }];
            let route = Routes { torbox: true, upload: false };
            let receipt = l.clone().submission_add(o.clone(), takes(), plan.clone(), route, Go::Add(None, None)).await.unwrap();
            assert_eq!(receipt["submission"]["state"], "waiting", "{receipt}");
            let reloaded = serde_json::from_slice(&std::fs::read(&l.programs.file).unwrap()).unwrap();
            *l.programs.book() = reloaded;
            let repeat = l.clone().submission_add(o.clone(), takes(), plan.clone(), route, Go::Add(None, None)).await.unwrap();
            assert_eq!(repeat["submission"]["id"], receipt["submission"]["id"]);
            let mut other = plan;
            other.torrent_select.as_mut().unwrap().path = "other/.note".into();
            let changed = l.clone().submission_add(o, takes(), other, route, Go::Add(None, None)).await.unwrap();
            assert_eq!(changed["refused"], "key_used");
            let stored: Job = serde_json::from_slice(&serde_json::to_vec(&l.store().jobs[0]).unwrap()).unwrap();
            assert_eq!(stored.asked.as_ref().and_then(|a| a.torrent_select.as_ref()).unwrap().path, target);
            let job = stored;
            let ready = Entry { id: 8, ready: true, name: "Set".into(), files: files.into_iter().map(|(id, folder, name, size)| File {
                id, folder: if folder.is_empty() { vec![] } else { vec![folder.into()] }, name: name.into(), size, infected: false,
            }).collect(), ..Default::default() };
            if why.is_none() {
                let mut valid = std::mem::take(&mut *l.programs.book());
                l.send_to_torbox().await;
                l.split(&job, Section::Torrents, &ready).await;
                assert_eq!(l.store().jobs[0].id, job.id);
                let selector = valid.submissions[0].parts[0].torrent_select.as_mut().unwrap();
                let before = std::mem::replace(&mut selector.path, "stale.bin".into());
                *l.programs.book() = valid;
                l.send_to_torbox().await;
                l.split(&job, Section::Torrents, &ready).await;
                assert_eq!(l.store().jobs[0].id, job.id);
                l.programs.book().submissions[0].parts[0].torrent_select.as_mut().unwrap().path = before;
            }
            l.split(&job, Section::Torrents, &ready).await;
            let s = l.store();
            let [only] = s.jobs.as_slice() else { panic!("expected one job") };
            if let Some(why) = why {
                assert!(only.note.contains(why), "{}", only.note);
                assert_eq!(only.id, job.id);
            } else {
                assert!(matches!(only.work, Work::File { source: Source::TorBox { id: 8, file: 7, .. } }));
                assert_ne!(only.id, job.id);
            }
            drop(s);
            let _ = std::fs::remove_dir_all(&dir);
        }
    }

    #[tokio::test]
    async fn the_folder_that_was_checked_is_the_one_that_is_used() {
        let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
        let mut f = Found::default();
        (f.kind, f.url) = (Kind::TorBoxOnly, "https://share.example/f".into());
        // The settings of the service are others by now.
        let checked = crate::settings::Settings { dir: dir.join("checked").to_string_lossy().into_owned(), ..Default::default() };
        let plan = Plan { settings: Some(checked), torbox: true, start: "now".into(), ..Default::default() };
        l.add(vec![(0, Some(f))], plan).await;
        assert!(l.store().jobs[0].dir.starts_with(dir.join("checked")));
        let _ = std::fs::remove_dir_all(&dir);
    }
}
