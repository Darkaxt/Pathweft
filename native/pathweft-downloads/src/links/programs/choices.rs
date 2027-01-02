//! A choice of files inside one download stands in two places: the engine's session and the submissions that have it (docs/DOWNLOADS-PARITY.md,
//! Contracts 2 and 3). Whoever makes it, a program, the owner in Details or a change of the list, it is written down before the engine is told,
//! and the files read as chosen or cancelled only once the engine has it in its session. A cut or a lost answer in between leaves the note, and
//! the next round carries it out.

use super::full::has_number;
use super::joined::root_of;
use super::lists::Hand;
use super::routes::{named, whose};
use super::*;
use crate::links::torrent_files::PAUSED;

const LATER: &str = "It is not known yet whether the engine took the choice of files; Pathweft goes on with it. Ask for the state";
const BUSY: &str = "An earlier choice of its files is still being carried out; ask for the state and try again";
/// What a file says that a choice left out. Another choice brings it back.
pub(super) const NOT_CHOSEN: &str = "Not chosen";

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub(super) struct Choice {
    /// Its download can get another id meanwhile; this stays.
    key: String,
    pub(super) gid: String,
    /// The files that are fetched from now on, as the engine numbers them.
    list: String,
    says: Vec<Says>,
    /// It only waited for its files. Every pause takes this back before the engine is told.
    start: bool,
    /// Others have the download too: only the files of the one that chose change (TORR-08).
    #[serde(default, skip_serializing_if = "no")]
    apart: bool,
    /// The owner chose, in Details: the files are his from the moment on that the engine is told (#995).
    #[serde(default, skip_serializing_if = "no")]
    owner: bool,
    /// The folder of a torrent of several files.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub(super) root: Option<String>,
}

/// What a submission says once the engine has the choice: its files by their places.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
struct Says {
    id: String,
    on: Vec<usize>,
    off: Vec<usize>,
    /// The program itself took these out.
    gone: Vec<usize>,
    /// Files of the torrent that it did not have before.
    new: Vec<(usize, String, u64)>,
    /// Of a torrent it waited to choose from, how many files that has: each keeps its number, chosen or not.
    #[serde(default, skip_serializing_if = "none")]
    count: usize,
}

impl Choice {
    pub(super) fn names_rows_of(&self, id: &str) -> bool {
        self.says.iter().any(|s| s.id == id)
    }

    /// These rows of the submission, in their order, are gone.
    pub(super) fn rows_went(&mut self, id: &str, went: &[usize]) {
        for s in self.says.iter_mut().filter(|s| s.id == id) {
            for places in [&mut s.on, &mut s.off, &mut s.gone] {
                places.retain(|at| went.binary_search(at).is_err());
                places.iter_mut().for_each(|at| *at -= went.partition_point(|w| *w < *at));
            }
        }
    }

    pub(super) fn numbers(&self) -> Vec<usize> {
        self.list.split(',').filter_map(|n| n.parse().ok()).collect()
    }

    /// The name of a file that is new to this submission.
    pub(super) fn name_of(&self, id: &str, file: usize) -> Option<&str> {
        self.says.iter().find(|s| s.id == id)?.new.iter().find(|(n, ..)| *n == file).map(|(_, name, _)| name.as_str())
    }

    pub(super) fn and_start(mut self, start: bool) -> Self {
        self.start = start;
        self
    }

    pub(super) fn without(mut self, id: &str, at: usize) -> Self {
        for s in self.says.iter_mut().filter(|s| s.id == id) {
            s.off.retain(|n| *n != at);
            s.gone.push(at);
        }
        self
    }
}

impl Book {
    /// What comes of fetching only these files of a download, of which `d` is the engine's row, for every submission that has it. `by`: the
    /// submission that chose; a file that is new comes to that one, or to the only one there is when the owner does not have the download too.
    pub(super) fn choice(&self, gid: &str, d: &Value, files: &[usize], by: Option<&str>) -> Choice {
        let mut files = files.to_vec();
        files.sort_unstable();
        files.dedup();
        let wanted: HashSet<usize> = files.iter().copied().collect();
        let row = from_engine(d);
        // One that let go of the download altogether stays out of it.
        let in_it = |i: &Item| gid_of(&i.id) == gid && i.file > 0 && !i.alone && (i.state != State::Cancelled || i.error == NOT_CHOSEN);
        let unchosen = |s: &Submission| s.items.iter().any(|i| gid_of(&i.id) == gid && s.row_for_all(i));
        // One that joined a download whose files are chosen makes its own choice.
        let follows = |s: &Submission| s.items.iter().any(|i| gid_of(&i.id) == gid && s.holds_place(i) && (!s.stands_by(i) || d["pathweftChoose"] == "true"));
        let apart = row.holds == 0 && by.is_some_and(|id| self.goes_apart(gid, id));
        let automatic = |s: &Submission| s.items.iter().any(|i| gid_of(&i.id) == gid && s.parts.get(i.part).is_some_and(|p| p.choose && p.torrent_select.is_some()));
        let of: Vec<&Submission> = self.submissions.iter().filter(|s| by == Some(s.id.as_str()) || !apart && !automatic(s) && (s.items.iter().any(in_it) || follows(s))).collect();
        let only = of.len() == 1 && !of[0].items.iter().any(|i| gid_of(&i.id) == gid && i.shared);
        let says = of.iter().map(|s| {
            let mut says = Says { id: s.id.clone(), on: Vec::new(), off: Vec::new(), gone: Vec::new(), new: Vec::new(), count: 0 };
            let mut has = HashSet::new();
            for (at, i) in s.items.iter().enumerate().filter(|(_, i)| gid_of(&i.id) == gid && i.file > 0 && !i.alone) {
                let Some(n) = i.own(&row).map(|f| f.index) else { continue };
                has.insert(n);
                match (wanted.contains(&n), i.state) {
                    (true, State::Cancelled) => says.on.push(at),
                    (false, State::Open | State::Failed) => says.off.push(at),
                    _ => {}
                }
            }
            // A torrent in a link list numbers its files in its own way. One that waited for the choice has none of them yet.
            if row.holds == 0 && (unchosen(s) || by == Some(s.id.as_str()) || by.is_none() && only) {
                let all = named(d);
                says.count = if unchosen(s) { waiting::most(&all) } else { 0 };
                says.new = all.into_iter().filter(|(n, ..)| wanted.contains(n) && !has.contains(n)).collect();
            }
            says
        }).collect();
        let list = files.iter().map(usize::to_string).collect::<Vec<_>>().join(",");
        Choice { key: hex::encode(rand::random::<[u8; 8]>()), gid: gid.into(), list, says, start: false, apart, owner: by.is_none(), root: root_of(d) }
    }

    /// Somebody else has this download too, or it was there before this submission came.
    fn goes_apart(&self, gid: &str, id: &str) -> bool {
        let joined = |s: &Submission| s.items.iter().any(|i| gid_of(&i.id) == gid && s.parts.get(i.part).is_some_and(|p| p.joined));
        self.shares_gid(gid, id) || self.submissions.iter().any(|s| s.id == id && joined(s))
    }

    /// Their download has another id now; a file that was left out of it can be chosen again.
    pub(super) fn follow_choices(&mut self, old: &str, new: &str) {
        self.choices.iter_mut().filter(|c| c.gid == old).for_each(|c| c.gid = new.into());
        for i in self.submissions.iter_mut().flat_map(|s| s.items.iter_mut()).filter(|i| gid_of(&i.id) == old && i.file > 0 && !i.alone && i.state == State::Cancelled) {
            i.id = index_of(&i.id).map_or_else(|| new.to_string(), |n| file_id(new, n));
        }
    }

    /// The choices of this download, or of all, do not start it any more; tells which would have.
    fn hold(&mut self, gid: Option<&str>) -> Vec<String> {
        self.choices.iter_mut().filter(|c| c.start && gid.is_none_or(|g| g == c.gid)).map(|c| {
            c.start = false;
            c.key.clone()
        }).collect()
    }

    fn start_again(&mut self, held: &[String]) {
        self.choices.iter_mut().filter(|c| held.contains(&c.key)).for_each(|c| c.start = true);
    }

    fn settle(&mut self, key: &str) {
        let Some(at) = self.choices.iter().position(|c| c.key == key) else { return };
        let c = self.choices.remove(at);
        for says in c.says {
            let Some(s) = self.submissions.iter_mut().find(|s| s.id == says.id) else { continue };
            let Some(one) = s.items.iter().find(|i| gid_of(&i.id) == c.gid).cloned() else { continue };
            // The row that stood for all files becomes the first that was chosen; the places of the others stay. Cancelled meanwhile, it stays so.
            let mut place = s.items.iter().position(|i| gid_of(&i.id) == c.gid && s.row_for_all(i));
            let gone = one.file == 0 && place.is_none();
            let has: HashSet<usize> = s.items.iter().filter(|i| gid_of(&i.id) == c.gid).filter_map(Item::number_inside).collect();
            let part = s.parts.get(one.part).cloned().unwrap_or_default();
            // One that failed has its message, also when it is tried again; and who takes a file out does not choose.
            let first = |i: &Item| gid_of(&i.id) == c.gid && i.file > 0 && i.state == State::Open && i.error.is_empty() && s.parts.get(i.part).is_some_and(|p| p.choose);
            let never: Vec<usize> = says.off.iter().copied().filter(|at| says.gone.is_empty() && s.items.get(*at).is_some_and(first)).collect();
            for (at, i) in s.items.iter_mut().enumerate().filter(|(_, i)| gid_of(&i.id) == c.gid && i.state != State::Complete) {
                if says.on.contains(&at) {
                    (i.state, i.missing, i.paused) = (State::Open, None, c.apart && part.paused);
                    i.error.clear();
                } else if says.off.contains(&at) {
                    (i.state, i.error) = (State::Cancelled, NOT_CHOSEN.into());
                } else if says.gone.contains(&at) {
                    i.state = State::Cancelled;
                    i.error.clear();
                }
            }
            if let Some(at) = place {
                s.arrange(at, says.count.max(waiting::most(&says.new)));
            }
            let mut given = s.given();
            for (file, name, size) in says.new.into_iter().filter(|(file, ..)| !gone && !has.contains(file)) {
                let at = part.place(c.root.as_deref(), &name);
                let new = Item { id: c.gid.clone(), name, size, file, path: String::new(), done: 0, state: State::Open, error: String::new(), missing: None, at, place: String::new(), paused: c.apart && part.paused, paused_at: None, torbox: Some(false), ..one.clone() };
                s.put(place.take(), new, &mut given);
            }
            for i in s.items.iter().filter(|i| gid_of(&i.id) == c.gid) {
                // The other downloads of a link list still wait.
                let more = !i.place.is_empty() && s.items.iter().any(|o| o.part == i.part && gid_of(&o.id) != c.gid && o.state == State::Open);
                if let Some(p) = s.parts.get_mut(i.part).filter(|_| !more) {
                    (p.choose, p.names, p.later) = (false, p.names && !p.later, false);
                    // Chosen by itself it was told the places of its files with the choice.
                    p.place_due |= p.joined && !c.apart;
                }
            }
            s.number_files();
            self.drop_unchosen(&says.id, &never);
        }
    }

    /// A submission has this download, of which `d` is the engine's row, and waits for its files to be chosen, not paused on purpose.
    fn waits(&self, gid: &str, d: &Value) -> bool {
        let live = from_engine(d).live;
        let here = |s: &Submission, i: &Item| gid_of(&i.id) == gid && (!s.stands_by(i) || d["pathweftChoose"] == "true");
        self.submissions.iter().any(|s| s.items.iter().any(|i| here(s, i) && s.waits_still(i, &live) && s.parts.get(i.part).is_some_and(|p| !p.paused)))
    }

    /// The link that brought this download is still on its way into the engine, or its files have no names yet.
    fn coming(&mut self, d: &Value) -> bool {
        let mark = d["pathweftMark"].as_str().and_then(|m| m.split('/').next()).and_then(whose);
        mark.is_some_and(|(id, part)| self.part(id, part).is_some_and(|(p, _)| p.hand != Hand::Done || p.names))
    }
}

impl Links {
    /// DL-24, PROG-19: which files of a download are fetched, by its id, as Details and a change of the list choose them. Every submission that
    /// has the download says the same afterwards. `start`: it only waited for this.
    #[cfg(test)]
    pub(in crate::links) async fn choose_files(&self, gid: &str, files: &[usize], start: bool) -> Result<(), String> {
        self.choose_files_if(gid, files, start, None).await
    }

    pub async fn choose_files_if(&self, gid: &str, files: &[usize], start: bool, expected_held: Option<bool>) -> Result<(), String> {
        if files.is_empty() {
            return Err("Choose at least one file".into());
        }
        if gid.starts_with("job-") {
            return Err("Its files are not known yet".into());
        }
        let _one = self.programs.one.lock().await;
        self.settle_choices().await;
        if let Some(reason) = self.automatic_torrent_hold(gid) {
            return Err(reason);
        }
        self.name_files().await;
        let d = self.rpc.tell_status(gid).await?;
        // A Details draft belongs to the hold state it was edited in. Check under
        // the same lock as program_take, after settling any earlier choice.
        if expected_held.is_some_and(|held| held != (d["pathweftChoose"] == "true")) {
            return Err("The file choice changed. Review the refreshed file list before applying.".into());
        }
        let there = |n: &usize| d["files"].as_array().into_iter().flatten().any(|f| f["index"].as_str() == Some(n.to_string().as_str()));
        if !files.iter().all(there) {
            return Err("It has no file of that number".into());
        }
        let (choice, waits) = {
            let mut b = self.programs.book();
            if expected_held.is_some() && b.choices.iter().any(|c| c.gid == gid) {
                return Err(BUSY.into());
            }
            if b.coming(&d) {
                return Err("It is being added this moment; try again".into());
            }
            (b.choice(gid, &d, files, None), b.waits(gid, &d))
        };
        let choice = choice.and_start(start || waits);
        if !choice.says.is_empty() {
            return self.choose(choice).await;
        }
        // No submission has it: there is nothing to keep in step.
        self.select(gid, &choice.list, start, choice.owner).await.map_err(|e| super::super::plain_error(&e.to_string()))?;
        if start {
            self.go_on(gid).await?;
        } else {
            self.waits_no_more(gid).await??;
        }
        self.rpc.save_session().await.map(|_| ()).map_err(|_| "The files are chosen, but the downloads service could not write that down; after a restart the earlier choice may be back".into())
    }

    /// Writes the choice down and carries it out. After an error the submissions are as they were, or the note is there and a later round goes on.
    pub(super) async fn choose(&self, choice: Choice) -> Result<(), String> {
        let key = choice.key.clone();
        {
            let mut b = self.programs.book();
            if b.choices.iter().any(|c| c.gid == choice.gid) {
                return Err(BUSY.into());
            }
            b.choices.push(choice);
        }
        if self.programs.save().is_err() {
            self.programs.book().choices.retain(|c| c.key != key);
            return Err("Pathweft could not write its files; nothing was changed".into());
        }
        self.settle_choice(&key).await
    }

    fn chosen_now(&self, key: &str) -> Option<Choice> {
        self.programs.book().choices.iter().find(|c| c.key == key).cloned()
    }

    async fn settle_choice(&self, key: &str) -> Result<(), String> {
        let Some(c) = self.chosen_now(key) else { return Ok(()) };
        if c.apart && let Err(e) = self.choose_apart(&c).await {
            // Asked for again nothing is added twice, so nothing is left open.
            let _ = self.programs.commit(|b| {
                b.choices.retain(|now| now.key != key);
                b.shorten();
                true
            }).is_ok();
            return Err(e);
        }
        match if c.apart { Ok(()) } else { self.select(&c.gid, &c.list, c.start, c.owner).await } {
            Ok(()) => {}
            Err(CallError::Rejected(e)) => {
                // Under another id by now, that one is asked in the next round.
                let mut found = false;
                let done = self.programs.commit(|b| {
                    let before = b.choices.len();
                    b.choices.retain(|now| now.key != key || now.gid != c.gid);
                    found = b.choices.len() != before;
                    if found {
                        b.shorten();
                    }
                    found
                }).is_ok();
                return Err(if found && done { super::super::plain_error(&e) } else { LATER.into() });
            }
            Err(CallError::Uncertain(_)) => return Err(LATER.into()),
        }
        let went = if c.apart { Ok(()) } else { self.let_go(key).await? };
        if self.rpc.save_session().await.is_err() {
            return Err(LATER.into());
        }
        {
            // Between two changes of an id, never during one.
            let _lists = self.store();
            let done = self.programs.commit(|b| {
                b.settle(key);
                b.shorten();
                true
            });
            // It cannot be written: the choice stays open, and a later round goes on with it.
            if done.is_err() {
                return Err(LATER.into());
            }
        }
        went
    }

    /// The choice of one of several that share a download: its files are added, and those it leaves go when nobody else wants them.
    async fn choose_apart(&self, c: &Choice) -> Result<(), String> {
        let Some(says) = c.says.first() else { return Ok(()) };
        let undecided = self.rpc.tell_status(&c.gid).await?["pathweftChoose"] == "true";
        if undecided {
            drop(self.programs.commit(|b| b.wait_apart(&c.gid, &says.id))?);
        }
        let (wants, left, stop) = {
            let b = self.programs.book();
            let Some(s) = b.submissions.iter().find(|s| s.id == says.id) else { return Ok(()) };
            let left: Vec<usize> = says.off.iter().chain(&says.gone).filter_map(|at| index_of(&s.items.get(*at)?.id)).collect();
            let part = s.items.iter().find(|i| gid_of(&i.id) == c.gid).and_then(|i| s.parts.get(i.part));
            (b.wants(c, &says.id), left, part.is_some_and(|p| p.paused))
        };
        if undecided && stop {
            // The widening below would let it go for a moment.
            self.select(&c.gid, &c.list, false, false).await.map_err(|e| super::super::plain_error(&e.to_string()))?;
        }
        let gid = self.want_files(&c.gid, &wants).await?.gid;
        if !left.is_empty() {
            self.let_go_numbers(&says.id, &gid, &left, false).await?;
        }
        self.run_or_stop(&says.id, &gid, &c.numbers(), stop).await
    }

    /// The choices that a cut or a lost answer left half way.
    pub(super) async fn settle_choices(&self) {
        let open: Vec<String> = self.programs.book().choices.iter().map(|c| c.key.clone()).collect();
        for key in open {
            let _ = self.settle_choice(&key).await;
        }
    }

    /// Lets the download of a choice go. The outer error: it is not known to run, and a later round looks again. Telling it twice undoes nobody's
    /// pause: every pause takes the start back first, and that is written down (`hold_choices`).
    async fn let_go(&self, key: &str) -> Result<Result<(), String>, String> {
        // No pause comes between the look and the start.
        let _go = self.programs.go.lock().await;
        let Some(c) = self.chosen_now(key) else { return Ok(Ok(())) };
        if !c.start {
            return self.waits_no_more(&c.gid).await;
        }
        let held = |d: Value| d["status"] == "paused";
        if !held(self.rpc.tell_status(&c.gid).await.map_err(|_| LATER)?) {
            return Ok(Ok(()));
        }
        match self.rpc.call_checked("aria2.unpause", vec![json!(c.gid)]).await {
            Ok(_) => Ok(Ok(())),
            Err(CallError::Rejected(e)) => {
                let _ = self.waits_no_more(&c.gid).await;
                Ok(Err(super::super::plain_error(&e)))
            }
            // Only a download that is seen to run counts as started; one that cannot be read does not.
            Err(CallError::Uncertain(_)) if self.rpc.tell_status(&c.gid).await.is_ok_and(|d| !held(d)) => Ok(Ok(())),
            Err(CallError::Uncertain(_)) => Err(LATER.into()),
        }
    }

    /// Its files are chosen and it stays paused: from now on it is only that, also when the list is the same or its start was taken back (#771).
    pub(super) async fn waits_no_more(&self, gid: &str) -> Result<Result<(), String>, String> {
        let d = self.rpc.tell_status(gid).await.map_err(|_| LATER)?;
        if d["status"] != "paused" || d["pathweftChoose"] != "true" {
            return Ok(Ok(()));
        }
        match self.rpc.call_checked("aria2.changeOption", vec![json!(gid), json!({ "pause-metadata": "false" })]).await {
            Ok(_) => Ok(Ok(())),
            Err(CallError::Rejected(e)) => Ok(Err(super::super::plain_error(&e))),
            Err(CallError::Uncertain(_)) => Err(LATER.into()),
        }
    }

    /// Before this download, or every one, is paused: a choice that is still open does not start it any more, also after a restart. An error,
    /// with nothing changed, when that cannot be written down.
    /// How many starts it took back: with one, something has changed also when the engine then pauses nothing (#643).
    pub async fn hold_choices(&self, gid: Option<&str>) -> Result<usize, String> {
        let _go = self.programs.go.lock().await;
        self.hold(gid).map(|held| held.len())
    }

    /// Pause all, as far as it is ours: the open choices, and the waiting jobs and magnets, or neither of them.
    pub async fn pause_all(&self) -> Result<Value, String> {
        let _go = self.programs.go.lock().await;
        let held = self.hold(None)?;
        self.pause_jobs(held)
    }

    /// `changed` jobs, `held` starts. `error`: nothing is paused, but that the starts are back could not be written down.
    fn pause_jobs(&self, held: Vec<String>) -> Result<Value, String> {
        match self.pause(None, true) {
            Ok(changed) => Ok(json!({ "changed": changed + self.magnets.hold(None), "held": held.len() })),
            Err(e) if held.is_empty() => Err(e),
            Err(e) => {
                self.programs.book().start_again(&held);
                match self.programs.save() {
                    Ok(_) => Err(e),
                    Err(_) => Ok(json!({ "changed": 0, "held": held.len(), "error": "Nothing was paused, as Pathweft could not write its files; after a restart a download whose files were just chosen may stay paused" })),
                }
            }
        }
    }

    fn hold(&self, gid: Option<&str>) -> Result<Vec<String>, String> {
        let held = self.programs.book().hold(gid);
        if held.is_empty() || self.programs.save().is_ok() {
            return Ok(held);
        }
        self.programs.book().start_again(&held);
        Err("Pathweft could not write its files, so nothing was paused".into())
    }

    /// A download that was held goes on; one that runs already is left as it is.
    pub(super) async fn go_on(&self, id: &str) -> Result<(), String> {
        if id.starts_with("job-") {
            return self.start_chosen_job(id);
        }
        if self.rpc.tell_status(id).await?["status"] == "paused" { self.engine_does("aria2.unpause", id).await } else { Ok(()) }
    }

    /// Which files of a download are fetched. One that runs goes on meanwhile, as with a join: only what changes is started or stopped.
    /// `start`: it is let go next, which ends its waiting for a choice; one that stays paused is told here.
    /// `owner`: he chose. In the same turn they are written down as his, so that no program lets go of one in between; not when it is refused.
    async fn select(&self, gid: &str, list: &str, start: bool, owner: bool) -> Result<(), CallError> {
        // Another change of its files reads and writes the same options.
        let _turn = self.torrents.turn.lock().await;
        if !owner {
            return self.tell_choice(gid, list, start).await;
        }
        let files = list.split(',').filter_map(|n| n.parse().ok()).collect();
        let before = self.choose_as_owner(gid, &files).map_err(CallError::Rejected)?;
        let told = self.tell_choice(gid, list, start).await;
        if matches!(told, Err(CallError::Rejected(_))) {
            self.not_chosen(gid, before);
        }
        told
    }

    async fn tell_choice(&self, gid: &str, list: &str, start: bool) -> Result<(), CallError> {
        let options = self.rpc.call_checked("aria2.getOption", vec![json!(gid)]).await?;
        let had = |name: &str| options[name].as_str().unwrap_or("");
        if had("select-file") == list {
            return Ok(());
        }
        let mut change = json!({ "select-file": list });
        // A file that was paused by itself stays so; one that comes back runs.
        if !had(PAUSED).is_empty() {
            let stays = |n: &&str| n.parse().is_ok_and(|n| has_number(had(PAUSED), n) && (had("select-file").is_empty() || has_number(had("select-file"), n)));
            change[PAUSED] = json!(list.split(',').filter(stays).collect::<Vec<_>>().join(","));
        }
        // One that runs would stop and start for this.
        if !start && had("pause-metadata") == "true" {
            change["pause-metadata"] = json!("false");
        }
        let mut answer = self.rpc.call_checked("aria2.changeOption", vec![json!(gid), change.clone()]).await;
        // It has all of its files and only shares them: with others it has to begin again, and there is nothing that this stops.
        if matches!(&answer, Err(CallError::Rejected(e)) if e.contains("is just finished")) {
            change["pathweft-restart"] = json!("true");
            answer = self.rpc.call_checked("aria2.changeOption", vec![json!(gid), change]).await;
        }
        match answer {
            Ok(_) => Ok(()),
            // The answer was lost: the engine says what it has.
            Err(CallError::Uncertain(_)) if self.selected(gid).await.is_ok_and(|now| now == list) => Ok(()),
            Err(e) => Err(e),
        }
    }

    /// Also a choice that waits for the download's next start.
    pub(super) async fn selected(&self, gid: &str) -> Result<String, CallError> {
        let options = self.rpc.call_checked("aria2.getOption", vec![json!(gid)]).await?;
        Ok(options["select-file"].as_str().unwrap_or("").to_string())
    }
}

#[cfg(test)]
mod tests {
    use super::super::super::replacement::tests::{mock_rpc, test_links};
    use super::super::lists::Part;
    use super::*;

    /// What a torrent of three files has chosen, whether it is held, and what the engine cannot do.
    #[derive(Default)]
    struct Torrent {
        list: String,
        held: bool,
        choosing: bool,
        metadata_pending: bool,
        no_session: bool,
        /// The change is not taken and its answer is lost.
        deaf: bool,
        /// The same of its start.
        stuck: bool,
        /// So many answers about its state are lost once it was told to start.
        blind: usize,
        said: Vec<String>,
    }

    /// The first two files of it belong to the submission "sub-x".
    async fn links(t: &Arc<Mutex<Torrent>>, choose: bool) -> (Arc<Links>, PathBuf) {
        let t = Arc::clone(t);
        let (l, dir) = test_links(mock_rpc(move |method, params| {
            let ok = |v: Value| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": v });
            let mut t = t.lock().unwrap();
            t.said.push(method.to_string());
            let row = |t: &Torrent| {
                let files = [1, 2, 3].map(|n| json!({ "index": n.to_string(), "path": format!("D:/Out/{n}.bin"), "length": "4", "selected": t.list.contains(&n.to_string()).to_string() }));
                json!({ "gid": "t", "status": if t.held { "paused" } else { "active" }, "pathweftChoose": t.choosing.then_some("true"), "pathweftMark": "sub-x:0", "dir": "D:/Out", "totalLength": if t.metadata_pending { "0" } else { "12" }, "files": files })
            };
            match method {
                "aria2.tellStatus" if t.blind > 0 && t.said.iter().any(|m| m == "aria2.unpause") => {
                    t.blind -= 1;
                    json!({})
                }
                "aria2.tellStatus" => ok(row(&t)),
                "aria2.pause" => {
                    t.held = true;
                    ok(json!("t"))
                }
                "aria2.tellActive" => ok(json!([row(&t)])),
                "aria2.tellWaiting" if t.metadata_pending && t.held && params[1] == 0 => ok(json!([row(&t)])),
                "aria2.tellWaiting" | "aria2.tellStopped" => ok(json!([])),
                "aria2.getOption" => ok(json!({ "select-file": t.list })),
                "aria2.changeOption" if t.deaf => json!({}),
                "aria2.changeOption" => {
                    t.list = params[2]["select-file"].as_str().unwrap().into();
                    ok(json!("OK"))
                }
                "aria2.unpause" if t.stuck => json!({}),
                "aria2.unpause" | "aria2.unpauseChosen" => {
                    t.held = false;
                    t.choosing = false;
                    ok(json!("t"))
                }
                "aria2.saveSession" if t.no_session => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": "The disk is full" } }),
                _ => ok(json!("OK")),
            }
        }).await);
        {
            let mut b = l.programs.book();
            let o = Order { program: "p1".into(), name: "Example".into(), key: "k".into(), fingerprint: "f".into(), folder: "D:/Out".into() };
            let items = [1, 2].map(|n| Item { file: n, name: format!("{n}.bin"), size: 4, id: "t".into(), state: State::Open, error: String::new(), ..Item::of(&Found::default()) });
            b.begin_with(o, items.into(), vec![Part { source: "s".into(), choose, ..Default::default() }]);
            (b.submissions[0].id, b.adding) = ("sub-x".into(), None);
        }
        (l, dir)
    }

    fn states(l: &Links) -> Vec<(usize, State)> {
        l.programs.book().submissions[0].items.iter().map(|i| (i.file, i.state)).collect()
    }

    #[tokio::test]
    async fn a_cut_leaves_a_choice_that_is_carried_out_afterwards() {
        let t = Arc::new(Mutex::new(Torrent { list: "1,2".into(), held: true, no_session: true, ..Default::default() }));
        let (l, dir) = links(&t, true).await;
        // The engine took it, but could not write it down: that is no success, and no file reads as left out.
        let v = l.program_take("sub-x", &[("s".into(), vec![1, 3])]).await.unwrap();
        assert_eq!((v["errors"][0]["message"].as_str(), t.lock().unwrap().list.as_str()), (Some(LATER), "1,3"));
        assert_eq!(states(&l), [(1, State::Open), (2, State::Open)]);
        assert!(l.program_take("sub-x", &[("s".into(), vec![2])]).await.unwrap()["errors"][0]["message"] == BUSY);
        // A cut: the engine starts with the choice it had on the disk, and the submissions with theirs.
        {
            let mut t = t.lock().unwrap();
            (t.list, t.held, t.no_session) = ("1,2".into(), true, false);
        }
        *l.programs.book() = serde_json::from_slice(&std::fs::read(&l.programs.file).unwrap()).unwrap();
        l.finish_lists().await;
        {
            let t = t.lock().unwrap();
            assert_eq!((t.list.as_str(), t.held), ("1,3", false));
        }
        assert_eq!(states(&l), [(1, State::Open), (3, State::Open)]);
        assert!(l.programs.book().choices.is_empty() && !std::fs::read_to_string(&l.programs.file).unwrap().contains("choice"));
        let _ = std::fs::remove_dir_all(&dir);
    }

    fn again(l: &Links) {
        *l.programs.book() = serde_json::from_slice(&std::fs::read(&l.programs.file).unwrap()).unwrap();
    }

    #[tokio::test]
    async fn exact_hold_blocks_public_starts_and_choices_without_hiding_an_independent_claim() {
        let t = Arc::new(Mutex::new(Torrent { held: true, choosing: true, list: "1,2".into(), ..Default::default() }));
        let (l, dir) = links(&t, true).await;
        {
            let mut b = l.programs.book();
            let s = &mut b.submissions[0];
            s.items.truncate(1);
            s.items[0].file = 0;
            s.parts[0].paused = true;
            s.parts[0].names = true;
            s.parts[0].later = true;
            s.parts[0].torrent_select = Some(crate::links::TorrentSelect { path: "2.bin".into(), size: Some(4) });
        }
        assert!(l.resume("t").await.is_err());
        assert_eq!(l.force_start("t", true).await.unwrap(), (false, true));
        assert_eq!(l.resume_many(&["t".into()]).await.unwrap()["left"], json!(["t"]));
        l.resume_all_with_choices().await.unwrap();
        assert!(l.choose_files_if("t", &[1], true, None).await.is_err());
        assert_eq!(l.program_take("sub-x", &[("s".into(), vec![1])]).await.unwrap()["refused"], "not_ready");
        let view = l.program_status("sub-x").await.unwrap();
        assert_eq!(view["submission"]["files"][0]["phase"], "verifying_torrent_path");
        {
            let state = t.lock().unwrap();
            assert_eq!((state.held, state.list.as_str()), (true, "1,2"));
            assert!(!state.said.iter().any(|m| m.starts_with("aria2.unpause") || m == "aria2.changeOption"));
        }
        {
            let mut b = l.programs.book();
            b.refuse("sub-x", 0, "The exact torrent member was not found");
            let (part, _) = b.part("sub-x", 0).unwrap();
            (part.names, part.selection_failed) = (false, true);
        }
        l.programs.save().unwrap();
        let reopened = Programs::open(&dir).unwrap();
        *l.programs.book() = std::mem::take(&mut *reopened.book());
        assert_eq!(l.program_status("sub-x").await.unwrap()["submission"]["state"], "failed");
        let order = Order { program: "p1".into(), name: "Example".into(), key: "k".into(), fingerprint: "f".into(), folder: "D:/Out".into() };
        let selector = crate::links::TorrentSelect { path: "2.bin".into(), size: Some(4) };
        let repeated = l.program_find_selected(&order, Some(&selector)).await.unwrap();
        assert_eq!(repeated["submission"]["files"][0]["error"], "The exact torrent member was not found");
        assert_eq!(l.resume("t").await.unwrap_err(), "The exact torrent member was not found");
        assert_eq!(l.program_take("sub-x", &[("s".into(), vec![1])]).await.unwrap()["refused"], "bad_selection");
        l.resume_all_with_choices().await.unwrap();
        assert!(t.lock().unwrap().held);
        {
            let mut b = l.programs.book();
            let s = &mut b.submissions[0];
            s.items[0].state = State::Open;
            s.items[0].error.clear();
            (s.parts[0].names, s.parts[0].later, s.parts[0].selection_failed) = (true, true, false);
            let exact = s.items[0].clone();
            let o = Order { program: "p2".into(), name: "Other".into(), key: "k".into(), fingerprint: "f".into(), folder: dir.clone() };
            let id = b.begin_with(o, vec![Item { file: 1, name: "1.bin".into(), ..exact }], vec![Part::default()]);
            b.adding = None;
            b.submissions[0].parts[0].joined = true;
            let row = json!({"gid":"t","status":"active","dir":"D:/Out","bittorrent":{"info":{"name":"Set"}},"files":[{"index":"1","torrentPath":"1.bin","path":"D:/Out/1.bin","length":"4","selected":"true"},{"index":"2","torrentPath":"2.bin","path":"D:/Out/2.bin","length":"4","selected":"false"}]});
            let choice = b.choice("t", &row, &[2], Some("sub-x"));
            assert!(choice.apart);
            let key = choice.key.clone();
            b.choices.push(choice);
            b.settle(&key);
            assert!(b.submissions[0].items[0].paused);
            let other = b.submissions.iter().find(|s| s.id == id).unwrap();
            assert_eq!((other.items[0].file, other.items[0].state, other.items[0].paused), (1, State::Open, false));
        }
        assert!(l.automatic_torrent_hold("t").is_none());
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn paused_exact_metadata_restarts_without_releasing_the_payload_hold() {
        let t = Arc::new(Mutex::new(Torrent { held: true, metadata_pending: true, ..Default::default() }));
        let (l, dir) = links(&t, true).await;
        {
            let mut b = l.programs.book();
            b.submissions[0].items.truncate(1);
            b.submissions[0].items[0].file = 0;
            let p = &mut b.submissions[0].parts[0];
            (p.names, p.later, p.paused) = (true, true, true);
            p.torrent_select = Some(crate::links::TorrentSelect { path: "2.bin".into(), size: Some(4) });
        }
        l.programs.save().unwrap();
        let reopened = Programs::open(&dir).unwrap();
        *l.programs.book() = std::mem::take(&mut *reopened.book());
        assert_eq!(l.program_status("sub-x").await.unwrap()["submission"]["state"], "paused");
        assert!(l.resume("t").await.is_ok());
        { let mut e = t.lock().unwrap(); assert!(!e.held); e.held = true; }
        l.resume_all_with_choices().await.unwrap();
        { let mut e = t.lock().unwrap(); assert!(!e.held); e.held = true; }
        let resumed = l.program_change("sub-x", "resume", &[]).await.unwrap();
        assert_eq!(resumed["errors"], json!([]));
        {
            let mut e = t.lock().unwrap();
            assert!(!e.held && e.list.is_empty());
            assert!(e.said.iter().all(|m| m != "aria2.unpause" && m != "aria2.unpauseAll"));
            (e.metadata_pending, e.held, e.choosing) = (false, true, true);
        }
        assert!(l.resume("t").await.is_err());
        assert!(t.lock().unwrap().held);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn stale_held_details_cannot_replace_the_programs_choice() {
        let t = Arc::new(Mutex::new(Torrent { held: true, choosing: true, ..Default::default() }));
        let (l, dir) = links(&t, true).await;
        l.program_take("sub-x", &[("s".into(), vec![2])]).await.unwrap();
        {
            let mut t = t.lock().unwrap();
            assert_eq!((t.list.as_str(), t.held, t.choosing), ("2", false, false));
            t.said.clear();
        }
        assert!(l.choose_files_if("t", &[1, 2, 3], true, Some(true)).await.unwrap_err().contains("choice changed"));
        {
            let t = t.lock().unwrap();
            assert_eq!(t.list, "2");
            assert!(!t.said.iter().any(|m| matches!(m.as_str(), "aria2.changeOption" | "aria2.unpause" | "aria2.unpauseChosen")));
        }
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn a_choice_by_the_download_is_one_of_its_submission() {
        let t = Arc::new(Mutex::new(Torrent { list: "1,2".into(), ..Default::default() }));
        let (l, dir) = links(&t, false).await;
        l.program_take("sub-x", &[("s".into(), vec![1])]).await.unwrap();
        assert_eq!(states(&l), [(1, State::Open), (2, State::Cancelled)]);
        // Details, or a change of the list: what was left out comes back, also after a restart, and a file it never had is new.
        l.choose_files("t", &[2, 3], false).await.unwrap();
        again(&l);
        assert_eq!((t.lock().unwrap().list.as_str(), states(&l)), ("2,3", vec![(1, State::Cancelled), (2, State::Open), (3, State::Open)]));
        assert!(l.choose_files("t", &[4], false).await.is_err() && l.choose_files("t", &[], false).await.is_err());
        // An older choice that is still open is carried out before a newer one, never after it.
        t.lock().unwrap().deaf = true;
        assert_eq!(l.program_take("sub-x", &[("s".into(), vec![1])]).await.unwrap()["errors"][0]["message"], LATER);
        t.lock().unwrap().deaf = false;
        l.choose_files("t", &[1, 2], false).await.unwrap();
        l.finish_lists().await;
        assert_eq!((t.lock().unwrap().list.as_str(), states(&l)), ("1,2", vec![(1, State::Open), (2, State::Open), (3, State::Cancelled)]));
        // Under another id the files that were left out are still its own.
        l.programs.book().follow("t", "u");
        assert!(l.programs.book().submissions[0].items.iter().all(|i| i.id == format!("u#{}", i.file)));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn every_submission_that_has_the_download_follows_and_no_other() {
        let t = Arc::new(Mutex::new(Torrent { list: "1,2".into(), ..Default::default() }));
        let (l, dir) = links(&t, false).await;
        {
            let mut b = l.programs.book();
            let first = b.submissions[0].clone();
            b.submissions.push(Submission { id: "sub-y".into(), key: "l".into(), items: vec![first.items[1].clone()], ..first.clone() });
            let gone = Item { state: State::Cancelled, error: String::new(), ..first.items[0].clone() };
            b.submissions.push(Submission { id: "sub-z".into(), key: "m".into(), items: vec![gone], ..first });
        }
        l.choose_files("t", &[1, 3], false).await.unwrap();
        let of = |n: usize| l.programs.book().submissions[n].items.iter().map(|i| (i.file, i.state)).collect::<Vec<_>>();
        // Nobody asked for the third in a submission; the last one had let go of all of it.
        assert_eq!((of(0), of(1), of(2)), (vec![(1, State::Open), (2, State::Cancelled)], vec![(2, State::Cancelled)], vec![(1, State::Cancelled)]));
        l.choose_files("t", &[2], false).await.unwrap();
        assert_eq!((of(0), of(1), of(2)), (vec![(1, State::Cancelled), (2, State::Open)], vec![(2, State::Open)], vec![(1, State::Cancelled)]));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn a_pause_after_a_choice_wins_over_its_start() {
        for all in [false, true] {
            let t = Arc::new(Mutex::new(Torrent { list: "1,2".into(), held: true, deaf: true, ..Default::default() }));
            let (l, dir) = links(&t, true).await;
            assert_eq!(l.program_take("sub-x", &[("s".into(), vec![1])]).await.unwrap()["errors"][0]["message"], LATER);
            if all {
                l.hold_choices(None).await.unwrap();
            } else {
                assert_eq!(l.program_change("sub-x", "pause", &[]).await.unwrap()["errors"], json!([]));
            }
            t.lock().unwrap().deaf = false;
            again(&l);
            l.finish_lists().await;
            assert!(matches!(&*t.lock().unwrap(), Torrent { list, held: true, .. } if list == "1"));
            assert_eq!(states(&l), [(1, State::Open)]);
            assert_eq!(l.program_change("sub-x", "resume", &[1]).await.unwrap()["errors"], json!([]));
            assert!(!t.lock().unwrap().held);
            let _ = std::fs::remove_dir_all(&dir);
        }
    }

    #[tokio::test]
    async fn a_start_that_was_not_taken_is_told_again() {
        let t = Arc::new(Mutex::new(Torrent { list: "1,2".into(), held: true, stuck: true, ..Default::default() }));
        let (l, dir) = links(&t, true).await;
        // Details did not know that the submission waits for this; the service does.
        assert_eq!(l.choose_files("t", &[1], false).await.unwrap_err(), LATER);
        t.lock().unwrap().stuck = false;
        l.finish_lists().await;
        assert!(!t.lock().unwrap().held && l.programs.book().choices.is_empty());
        let _ = std::fs::remove_dir_all(&dir);

        // Neither the start nor its state is answered: that is no success, although the session can be saved.
        let t = Arc::new(Mutex::new(Torrent { list: "1,2".into(), held: true, stuck: true, blind: 1, ..Default::default() }));
        let (l, dir) = links(&t, true).await;
        assert_eq!(l.choose_files("t", &[1], true).await.unwrap_err(), LATER);
        assert!(t.lock().unwrap().held && l.programs.book().choices[0].start);
        t.lock().unwrap().stuck = false;
        l.finish_lists().await;
        assert!(!t.lock().unwrap().held && l.programs.book().choices.is_empty());
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn a_pause_after_the_start_stays_when_the_start_was_not_written_down() {
        for by_row in [true, false] {
            let t = Arc::new(Mutex::new(Torrent { list: "1,2".into(), held: true, no_session: true, ..Default::default() }));
            let (l, dir) = links(&t, true).await;
            // It runs, but the engine could not save that.
            assert_eq!(l.choose_files("t", &[1], true).await.unwrap_err(), LATER);
            assert!(!t.lock().unwrap().held);
            if by_row {
                // The window, a command and MCP: this first, then the engine.
                l.hold_choices(Some("t")).await.unwrap();
                l.engine_does("aria2.pause", "t").await.unwrap();
            } else {
                // It is paused, and that the engine could not write this down is said for each file.
                let v = l.program_change("sub-x", "pause", &[]).await.unwrap();
                let told: Vec<_> = v["errors"].as_array().unwrap().iter().map(|e| (e["number"].as_u64(), e["message"].as_str().unwrap().starts_with("It is paused, but"))).collect();
                assert_eq!(told, [(Some(1), true), (Some(2), true)]);
            }
            t.lock().unwrap().no_session = false;
            again(&l);
            l.finish_lists().await;
            assert!(t.lock().unwrap().held && l.programs.book().choices.is_empty());
            assert_eq!(states(&l), [(1, State::Open)]);
            let _ = std::fs::remove_dir_all(&dir);
        }
    }

    #[tokio::test]
    async fn pause_all_pauses_the_jobs_and_the_choices_or_neither() {
        let t = Arc::new(Mutex::new(Torrent { list: "1,2".into(), deaf: true, held: true, ..Default::default() }));
        let (l, dir) = links(&t, true).await;
        assert_eq!(l.choose_files("t", &[1], true).await.unwrap_err(), LATER);
        l.store().jobs = vec![crate::links::hand_over_tests::job(&[])];
        let now = |l: &Links| {
            let job = l.store().jobs[0].paused;
            (job, l.programs.book().choices[0].start)
        };
        // A folder in the place of a file: it cannot be written.
        for file in [dir.join("links.json"), l.programs.file.clone()] {
            let kept = std::fs::read(&file).ok();
            let _ = std::fs::remove_file(&file);
            std::fs::create_dir_all(file.join("x")).unwrap();
            assert!(l.pause_all().await.is_err());
            assert_eq!(now(&l), (false, true), "{}", file.display());
            std::fs::remove_dir_all(&file).unwrap();
            if let Some(kept) = kept {
                std::fs::write(&file, kept).unwrap();
            }
        }
        // The start is taken back and written down; then nothing can be written any more, not even that it is there again.
        let held = l.hold(None).unwrap();
        let files = [dir.join("links.json"), l.programs.file.clone()];
        for file in &files {
            let _ = std::fs::remove_file(file);
            std::fs::create_dir_all(file.join("x")).unwrap();
        }
        let v = l.pause_jobs(held).unwrap();
        assert!(v["error"].is_string() && v["held"] == 1 && now(&l) == (false, true), "{v}");
        for file in &files {
            std::fs::remove_dir_all(file).unwrap();
        }
        assert_eq!(l.pause_all().await, Ok(json!({ "changed": 1, "held": 1 })));
        assert_eq!(now(&l), (true, false));
        // A choice alone is told as well.
        l.store().jobs.clear();
        l.programs.book().choices[0].start = true;
        assert_eq!(l.pause_all().await, Ok(json!({ "changed": 0, "held": 1 })));
        again(&l);
        assert!(!l.programs.book().choices[0].start);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn a_pause_that_cannot_be_written_down_is_refused() {
        let t = Arc::new(Mutex::new(Torrent { list: "1,2".into(), no_session: true, held: true, ..Default::default() }));
        let (l, dir) = links(&t, true).await;
        let _ = l.choose_files("t", &[1], true).await;
        // A folder in the place of the file.
        std::fs::remove_file(&l.programs.file).unwrap();
        std::fs::create_dir_all(l.programs.file.join("x")).unwrap();
        assert!(l.hold_choices(Some("t")).await.is_err() && l.programs.book().choices[0].start);
        let v = l.program_change("sub-x", "pause", &[1, 2]).await.unwrap();
        assert!(!v["errors"].as_array().unwrap().is_empty() && !t.lock().unwrap().said.iter().any(|m| m == "aria2.pause"));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn one_file_goes_out_only_when_the_engine_has_it() {
        let t = Arc::new(Mutex::new(Torrent { list: "1,2".into(), deaf: true, ..Default::default() }));
        let (l, dir) = links(&t, false).await;
        let v = l.program_change("sub-x", "cancel", &[2]).await.unwrap();
        assert_eq!((v["errors"][0]["number"].as_u64(), states(&l)), (Some(2), vec![(1, State::Open), (2, State::Open)]));
        t.lock().unwrap().deaf = false;
        l.finish_lists().await;
        assert_eq!((t.lock().unwrap().list.as_str(), states(&l)), ("1", vec![(1, State::Open), (2, State::Cancelled)]));
        // The engine itself stops and starts it; from here it would lose its place.
        assert!(t.lock().unwrap().said.iter().all(|m| !m.ends_with("ause") && m != "aria2.changePosition"));
        let _ = std::fs::remove_dir_all(&dir);
    }
}
