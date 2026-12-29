//! A torrent whose files are still to be chosen (docs/DOWNLOADS-LIST.md, "Waiting for a choice of files"). Its submission has one row for it and
//! no copy of its files: they are read from the engine when somebody asks for the submission, and only the chosen ones become rows.

use super::super::plain_error;
use super::lists::Hand;
use super::*;
use std::collections::{BTreeMap, BTreeSet};

/// So many files of torrents are kept in memory at most, beside those of the submission that is asked for.
const MOST: usize = 100_000;
pub(super) const CHOOSE_FIRST: &str = "Its files are still to be chosen";
const BEHIND: &str = "Another download of this torrent is running";

/// A file by its number in the torrent, with its place there and its size.
type File = (usize, String, u64);
type List = Arc<Vec<File>>;

struct Known {
    gid: String,
    /// Downloads of one torrent share its list.
    torrent: String,
    files: List,
}

/// The files of the torrents that were asked for.
#[derive(Default)]
pub(super) struct Shown(Vec<Known>);

impl Shown {
    fn of(&self, gid: &str) -> Option<&List> {
        self.0.iter().find(|k| k.gid == gid).map(|k| &k.files)
    }

    fn size(&self) -> usize {
        let mut seen = HashSet::new();
        self.0.iter().filter(|k| seen.insert(k.torrent.as_str())).map(|k| k.files.len()).sum()
    }

    /// `asked`: the downloads whose files are needed now; the oldest of the others make room.
    fn keep(&mut self, one: Known, asked: &[String]) {
        self.0.push(one);
        while self.size() > MOST {
            let Some(at) = self.0.iter().position(|k| !asked.contains(&k.gid)) else { break };
            self.0.remove(at);
        }
    }
}

fn in_engine(id: &str) -> bool {
    !id.is_empty() && !id.starts_with("job-")
}

/// 0 while the description of a torrent is not there.
pub(super) fn length(d: &Value) -> u64 {
    d["totalLength"].as_str().and_then(|n| n.parse().ok()).unwrap_or(0)
}

fn torrent(d: &Value) -> Option<&str> {
    d["infoHash"].as_str().filter(|h| !h.is_empty())
}

/// The torrents that run.
pub(super) fn running(rows: &[Value]) -> HashSet<&str> {
    rows.iter().filter(|d| d["status"] == "active").filter_map(torrent).collect()
}

/// CHO-6: what a download waits for whose torrent runs in another one.
pub(super) fn behind(running: &HashSet<&str>, d: &Value) -> Option<String> {
    (d["status"] == "waiting" && torrent(d).is_some_and(|t| running.contains(t))).then(|| BEHIND.to_string())
}

/// CHO-7: the downloads whose files are still to be chosen, read before the engine starts: it must start none of them. An error when the list
/// is there and cannot be read; the engine does not start then either.
pub fn waiting_for_choice(downloads_dir: &Path) -> Result<Vec<String>, String> {
    let raw = super::super::session_file::read_there(&downloads_dir.join("programs.json"))?;
    // A damaged list is set aside when it is opened; what it knew is lost.
    let book: Book = raw.and_then(|r| serde_json::from_slice(&r).ok()).unwrap_or_default();
    Ok(book.awaited().into_iter().filter(|g| book.choices.iter().all(|c| c.gid != *g)).collect())
}

impl Submission {
    pub(super) fn waits_for_choice(&self, i: &Item) -> bool {
        self.parts.get(i.part).is_some_and(|p| p.choose && !p.names)
    }

    /// This row stands for all files of a torrent, which are still to be chosen.
    pub(super) fn holds_place(&self, i: &Item) -> bool {
        i.file == 0 && !i.alone && i.state == State::Open && in_engine(&i.id) && self.waits_for_choice(i)
    }

    /// An earlier version gave every file of such a torrent a row.
    fn has_all_rows(&self, part: usize) -> bool {
        let mut of = self.items.iter().filter(|i| i.part == part);
        let Some(first) = of.clone().next() else { return false };
        self.parts[part].choose && !self.parts[part].names && of.all(|i| i.file > 0 && !i.alone && i.place.is_empty() && i.state == State::Open && in_engine(&i.id) && i.id == first.id)
    }
}

impl Book {
    fn files_of(&self, s: &Submission, i: &Item) -> Option<&List> {
        if s.holds_place(i) { self.shown.of(&i.id) } else { None }
    }

    /// What stands under each number of a submission: the place of its row, and of a torrent that waits the file. The first file has the number
    /// of the row, the others follow after all rows; when some are chosen they take the same places.
    pub(super) fn numbered<'a>(&'a self, s: &Submission) -> Vec<(usize, Option<&'a File>)> {
        let lists: Vec<Option<&List>> = s.items.iter().map(|i| self.files_of(s, i)).collect();
        let first = lists.iter().enumerate().map(|(at, l)| (at, l.and_then(|l| l.first())));
        let others = lists.iter().enumerate().flat_map(|(at, l)| l.iter().flat_map(|l| l.iter().skip(1)).map(move |f| (at, Some(f))));
        first.chain(others).collect()
    }

    /// The rows these numbers mean, and the numbers of files that are only shown: they are nothing by themselves until they are chosen. All files
    /// of a torrent are its row. None when there is no such number.
    pub(super) fn meant(&self, id: &str, files: &[usize]) -> Option<(Vec<usize>, Vec<usize>)> {
        if files.is_empty() {
            return Some(Default::default());
        }
        let s = self.submissions.iter().find(|s| s.id == id)?;
        let all = self.numbered(s);
        let (mut rows, mut only_shown) = (Vec::new(), Vec::new());
        let mut inside: BTreeMap<usize, Vec<usize>> = BTreeMap::new();
        for n in files.iter().copied().collect::<BTreeSet<_>>() {
            match all.get(n.checked_sub(1)?)? {
                (at, None) => rows.push(at + 1),
                (at, Some(_)) => inside.entry(*at).or_default().push(n),
            }
        }
        for (at, numbers) in inside {
            if self.files_of(s, &s.items[at]).is_some_and(|l| l.len() == numbers.len()) { rows.push(at + 1) } else { only_shown.extend(numbers) }
        }
        Some((rows, only_shown))
    }

    pub(super) fn view(&self, s: &Submission, lives: &HashMap<String, Live>) -> Value {
        let mut states = Vec::new();
        let files: Vec<Value> = self.numbered(s).into_iter().enumerate().map(|(n, (at, inside))| {
            let i = &s.items[at];
            let live = lives.get(&i.id);
            let paused = live.is_some_and(|l| l.state == "paused");
            let unread = paused && inside.is_none() && s.holds_place(i);
            let state = match i.state {
                State::Uncertain if self.adding.as_deref() == Some(&s.id) => "waiting",
                State::Uncertain => "uncertain",
                State::Complete => "complete",
                State::Cancelled => "cancelled",
                State::Failed => "failed",
                State::Open if unread => "waiting",
                State::Open if paused && s.waits_for_choice(i) => "choose_files",
                State::Open => live.map_or("waiting", |l| l.state),
            };
            states.push(state);
            let error = if state == "waiting" { "" } else { &i.error };
            let note = if unread { Some("Its files are being read") } else { live.and_then(|l| text(&l.note)) };
            let mut told = json!({ "number": n + 1, "url": i.url, "name": text(&i.name), "state": state, "size": (i.size > 0).then_some(i.size), "done": i.done,
                "speed": live.map_or(0, |l| l.speed), "path": text(&i.path), "error": text(error), "note": note,
                "retry_at": live.filter(|l| state == "waiting" && l.retry_at > 0).map(|l| l.retry_at), "with_account": live.is_some_and(|l| l.with_account) });
            if let Some(p) = s.parts.get(i.part) {
                told["source"] = json!(p.source);
                told["file"] = json!((i.file > 0).then_some(i.file));
                told["torbox"] = json!(live.map(|l| l.torbox));
                told["download"] = json!(text(&i.id));
            }
            if let Some((file, name, size)) = inside {
                // The row has the path of the first file.
                let folder = self.files_of(s, i).and_then(|l| l.first()).and_then(|(_, first, _)| i.path.strip_suffix(&first.replace('/', "\\")));
                (told["file"], told["name"], told["size"], told["done"]) = (json!(file), json!(name), json!((*size > 0).then_some(size)), json!(0));
                told["path"] = json!(folder.map(|f| format!("{f}{}", name.replace('/', "\\"))));
            }
            told
        }).collect();
        let state = ["uncertain", "needs_owner", "choose_files", "downloading", "waiting", "paused", "failed", "cancelled"].into_iter().find(|w| states.contains(w)).unwrap_or("complete");
        json!({ "id": s.id, "key": s.key, "program": s.program, "name": s.name, "folder": s.folder, "created": s.created, "state": state, "files": files })
    }

    /// The torrents in the engine that a submission still wants to choose from, also one it has paused itself: that is no reason to fetch all files.
    fn awaited(&self) -> BTreeSet<String> {
        let waits = |s: &Submission, i: &Item| !i.alone && i.place.is_empty() && matches!(i.state, State::Open | State::Failed) && in_engine(&i.id) && s.parts.get(i.part).is_some_and(|p| p.choose);
        self.submissions.iter().flat_map(|s| s.items.iter().filter(move |i| waits(s, i))).map(|i| i.id.clone()).collect()
    }

    fn holds_place_of(&self, gid: &str) -> bool {
        self.submissions.iter().any(|s| s.items.iter().any(|i| i.id == gid && s.holds_place(i)))
    }

    /// The jobs for the files of a torrent that TorBox has and whose files are still to be chosen, and how many torrents that are.
    fn torbox_waits(&self) -> (HashSet<String>, usize) {
        let (mut jobs, mut torrents) = (HashSet::new(), HashSet::new());
        for (at, s) in self.submissions.iter().enumerate() {
            for i in s.items.iter().filter(|i| i.alone && i.state == State::Open && i.id.starts_with("job-") && s.waits_for_choice(i)) {
                jobs.insert(i.id.clone());
                torrents.insert((at, i.part));
            }
        }
        (jobs, torrents.len())
    }

    /// CHO-5: one row instead of one for each file. True when something changed.
    pub(super) fn shorten(&mut self) -> bool {
        // These name rows by their places.
        if !self.choices.is_empty() || self.adding.is_some() {
            return false;
        }
        let mut any = false;
        for s in &mut self.submissions {
            for part in (0..s.parts.len()).filter(|n| s.has_all_rows(*n)).collect::<Vec<_>>() {
                let mut first = true;
                s.items.retain_mut(|i| {
                    if i.part != part {
                        return true;
                    }
                    if !std::mem::take(&mut first) {
                        return false;
                    }
                    (i.file, i.size, i.done) = (0, 0, 0);
                    i.name.clear();
                    i.path.clear();
                    true
                });
                any = true;
            }
        }
        any
    }

    /// One that waited runs: somebody started it by hand. The next round looks at it.
    pub(super) fn notice(&mut self, lives: &HashMap<String, Live>) {
        for s in &mut self.submissions {
            let parts: Vec<usize> = s.items.iter().filter(|i| s.holds_place(i) && lives.get(&i.id).is_some_and(|l| l.state != "paused")).map(|i| i.part).collect();
            for part in parts {
                s.parts[part].started = true;
            }
        }
    }

    /// The description of a link is there. The first: its files get rows now; not while they are to be chosen. The second: something changed.
    pub(super) fn described(&mut self, id: &str, part: usize, gid: &str, d: &Value) -> (bool, bool) {
        let settling = self.choices.iter().any(|c| c.gid == gid);
        let Some((p, _)) = self.part(id, part).filter(|(p, _)| p.hand == Hand::Done) else { return (false, false) };
        p.started = false;
        if !p.choose {
            return (true, false);
        }
        let held = d["status"] == "paused";
        if p.names {
            p.names = !held;
            return (false, held);
        }
        if held || settling || d["pathweftChoose"] == "true" || !["active", "waiting", "complete"].contains(&d["status"].as_str().unwrap_or("")) {
            return (false, false);
        }
        // It was started by hand, with all of its files.
        (p.choose, p.names) = (false, true);
        (true, true)
    }
}

impl Programs {
    /// The files of this download are still to be chosen for a submission.
    pub(in crate::links) fn awaits_choice(&self, gid: &str) -> bool {
        self.book().awaited().contains(gid)
    }

    /// CHO-2: jobs that Resume all leaves alone.
    pub(in crate::links) fn torbox_waits(&self) -> HashSet<String> {
        self.book().torbox_waits().0
    }
}

impl Links {
    /// Reads the files of the torrents that wait in this submission, once for each torrent.
    pub(super) async fn read_files(&self, id: &str, rows: &[Value]) {
        let gids: Vec<String> = {
            let b = self.programs.book();
            b.submissions.iter().filter(|s| s.id == id).flat_map(|s| s.items.iter().filter(move |i| s.holds_place(i))).map(|i| i.id.clone()).collect()
        };
        for gid in &gids {
            let Some(d) = rows.iter().find(|d| d["gid"] == gid.as_str() && length(d) > 0) else { continue };
            let torrent = torrent(d).unwrap_or(gid);
            let there = {
                let b = self.programs.book();
                if b.shown.of(gid).is_some() {
                    continue;
                }
                b.shown.0.iter().find(|k| k.torrent == torrent).map(|k| Arc::clone(&k.files))
            };
            let files = match there {
                Some(files) => files,
                None => {
                    let Ok(files) = self.rpc.call("aria2.getFiles", vec![json!(gid)]).await else { continue };
                    let mut row = d.clone();
                    row["files"] = files;
                    Arc::new(routes::named(&row))
                }
            };
            if !files.is_empty() {
                self.programs.book().shown.keep(Known { gid: gid.clone(), torrent: torrent.into(), files }, &gids);
            }
        }
    }

    /// The engine holds this torrent until its files are chosen; its row says so.
    async fn mark_waiting(&self, gid: &str) -> Result<(), CallError> {
        self.rpc.call_checked("aria2.changeOption", vec![json!(gid), json!({ "pause-metadata": "true" })]).await.map(|_| ())
    }

    /// Of a held torrent whose files are to be chosen the engine is told that. One it refuses stays paused all the same.
    pub(super) async fn hold_for_choice(&self, gid: &str) -> Result<(), String> {
        let waits = self.programs.book().holds_place_of(gid);
        match if waits { self.mark_waiting(gid).await } else { Ok(()) } {
            Err(CallError::Uncertain(e)) => Err(e),
            _ => Ok(()),
        }
    }

    /// CHO-2: a torrent that a submission waits for and that the engine only knows as paused, as those of 1.1.296, waits there too before
    /// everything is started. An error when that is not certain of one of them.
    async fn keep_waiting(&self) -> Result<(), String> {
        let waits = self.programs.book().awaited();
        if waits.is_empty() {
            return Ok(());
        }
        let rows = self.rpc.tell_waiting_all_keys(&["gid", "status", "totalLength", "pathweftChoose"]).await.map_err(|_| "The engine did not answer, so nothing was started")?;
        for d in rows.iter().filter(|d| d["status"] == "paused" && d["pathweftChoose"] != "true" && length(d) > 0) {
            let Some(gid) = d["gid"].as_str().filter(|g| waits.contains(*g)) else { continue };
            self.mark_waiting(gid).await.map_err(|e| {
                let why = match e {
                    CallError::Rejected(m) => plain_error(&m),
                    CallError::Uncertain(_) => "the engine's answer was lost".into(),
                };
                format!("Nothing was started: a torrent whose files are still to be chosen could not be held back ({why})")
            })?;
        }
        Ok(())
    }

    /// DL-34: Resume all: what is paused and what failed, but no torrent whose files are still to be chosen (CHO-2). Gives what could not be
    /// started, with its name, and how many still wait for a choice.
    pub async fn resume_all(&self) -> Result<(Vec<String>, usize), String> {
        {
            // No choice is carried out between the look and the start.
            let _one = self.programs.one.lock().await;
            self.keep_waiting().await?;
            // Not the engine's either then: it may have one of those that stay paused already (#490).
            self.pause(None, false)?;
            self.rpc.call_checked("aria2.unpauseAll", vec![]).await.map_err(|e| match e {
                CallError::Rejected(m) => plain_error(&m),
                CallError::Uncertain(_) => "The engine's answer was lost; look at the list".into(),
            })?;
        }
        let mut errors = Vec::new();
        let stopped = self.rpc.tell_stopped_all_keys(&["gid", "status", "pathweftFiles"]).await?;
        let taken: HashSet<String> = { let s = self.store(); s.replaced.iter().chain(s.in_moves()).chain(s.adding()).cloned().collect() };
        for d in stopped.iter().filter(|d| d["status"] == "error" && !taken.contains(d["gid"].as_str().unwrap_or(""))) {
            if let Err(e) = self.try_again(d["gid"].as_str().unwrap_or("")).await {
                let path = crate::rpc_client::first_file(d)["path"].as_str().unwrap_or("");
                let name = Path::new(path).file_name().and_then(|n| n.to_str()).unwrap_or("A download");
                errors.push(format!("{name}: {e}"));
            }
        }
        let _ = self.rpc.save_session().await;
        let waiting = self.paused_metadata_notes().await.len() + self.programs.book().torbox_waits().1;
        Ok((errors, waiting))
    }
}

#[cfg(test)]
mod tests;
