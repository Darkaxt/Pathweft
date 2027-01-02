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
const FAILED_UNREAD: &str = "The paused downloads were started, but the list of the failed ones could not be read, so none of those was tried again. Use Resume all once more for them";
const UNREAD: &str = "Its files could not be read; ask again";

/// A file by its number in the torrent, with its place there and its size.
type File = (usize, String, u64);
type List = Arc<Vec<File>>;

struct Known {
    gid: String,
    /// Downloads of one torrent share its list.
    torrent: String,
    files: List,
}

/// The largest number of a file; the engine lists them in this order.
pub(super) fn most(files: &[File]) -> usize {
    files.last().map_or(0, |(n, ..)| *n)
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

pub(super) fn in_engine(id: &str) -> bool {
    !id.is_empty() && !id.starts_with("job-")
}

/// What a row must have for `described`.
const DESCRIBED: &[&str] = &["gid", "status", "totalLength", "bittorrent", "pathweftChoose"];

/// The description of a torrent is there: the engine tells what is in it, or holds the torrent for a choice. All its files may be empty (#780).
pub(in crate::links) fn described(d: &Value) -> bool {
    d["bittorrent"].is_object() || d["pathweftChoose"] == "true" || d["totalLength"].as_str().is_some_and(|n| n != "0" && !n.is_empty())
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
    // Also one with a choice that was written down: the engine may not have it yet, and the next round carries it out and starts it.
    Ok(book.awaited().into_iter().collect())
}

const UNTOLD: &str = "The engine did not answer, so nothing was started";

fn not_held(e: CallError) -> String {
    let why = match e {
        CallError::Rejected(m) => plain_error(&m),
        CallError::Uncertain(_) => "the engine's answer was lost".into(),
    };
    format!("Nothing was started: a download whose files are still to be chosen could not be held back ({why})")
}

pub(super) fn said(e: CallError) -> String {
    match e {
        CallError::Rejected(m) => plain_error(&m),
        CallError::Uncertain(_) => "The engine's answer was lost; ask for the state".into(),
    }
}

impl Submission {
    pub(super) fn waits_for_choice(&self, i: &Item) -> bool {
        self.parts.get(i.part).is_some_and(|p| p.choose && !p.names)
    }

    /// The same by what the engine says of it: a download of a link list that was started or chosen by itself waits no more (#794).
    pub(super) fn waits_still(&self, i: &Item, live: &Live) -> bool {
        self.waits_for_choice(i) && !(live.free && self.parts.get(i.part).is_some_and(|p| p.held))
    }

    pub(super) fn waits_now(&self, i: &Item, live: Option<&Live>) -> bool {
        live.is_some_and(|l| (l.state == "paused" || i.alone || self.stands_by(i)) && self.waits_still(i, l))
    }

    /// This row stands for all files of a torrent, which are still to be chosen.
    pub(super) fn holds_place(&self, i: &Item) -> bool {
        self.row_for_all(i) && self.waits_for_choice(i)
    }

    /// The same, also when they are chosen as soon as the description is there.
    pub(super) fn row_for_all(&self, i: &Item) -> bool {
        i.file == 0 && !i.alone && i.state == State::Open && in_engine(&i.id) && self.parts.get(i.part).is_some_and(|p| p.choose && (!p.names || p.later))
    }

    /// It is to have files of a download that others have too; what that does now says nothing about it.
    pub(super) fn stands_by(&self, i: &Item) -> bool {
        i.file == 0 && !i.alone && self.parts.get(i.part).is_some_and(|p| p.joined && p.choose)
    }

    /// The same, also before its names are read, after a failure, and as a job of TorBox: whether its number means one of the files is not known.
    fn stands_for_files(&self, i: &Item) -> bool {
        i.file == 0 && !i.alone && matches!(i.state, State::Open | State::Failed) && !i.id.is_empty() && self.parts.get(i.part).is_some_and(|p| p.choose)
    }

    /// What this row is called in answers and requests.
    pub(super) fn number(&self, at: usize) -> usize {
        self.items.get(at).map(|i| i.number).filter(|n| *n > 0).unwrap_or(at + 1)
    }

    /// The highest number that was ever given out here. Rows are never taken out, but for those of `shorten`, whose numbers their part keeps.
    pub(super) fn given(&self) -> usize {
        let rows = self.items.iter().map(|i| i.number).max().unwrap_or(0);
        self.parts.iter().filter(|p| p.count > 0).map(|p| p.from + p.count - 1).fold(rows.max(self.items.len()), usize::max)
    }

    /// The files of the torrent that this row stands for get their numbers, for good: from the row's own on, or above all others when some were
    /// given since. False when nothing changes.
    pub(super) fn arrange(&mut self, at: usize, most: usize) -> bool {
        let (part, own) = (self.items[at].part, self.number(at));
        let given = self.given();
        let Some(p) = self.parts.get_mut(part).filter(|p| p.count < most) else { return false };
        let (from, had) = if p.count > 0 { (p.from, p.count) } else { (own, 1) };
        p.from = if most == had || from + had - 1 == given { from } else { given + 1 };
        p.count = most;
        self.items[at].number = p.from;
        true
    }

    /// A row for a file, in the place of another or at the end. `given`: the highest number so far.
    pub(super) fn put(&mut self, at: Option<usize>, mut i: Item, given: &mut usize) {
        let place = at.unwrap_or(self.items.len());
        let number = self.parts.get(i.part).and_then(|p| p.number(i.file)).unwrap_or_else(|| if at.is_some() { self.number(place) } else { *given + 1 });
        *given = number.max(*given);
        i.number = if number == place + 1 { 0 } else { number };
        if at.is_some() { self.items[place] = i } else { self.items.push(i) }
    }

    /// An earlier version gave every file of such a torrent a row.
    fn has_all_rows(&self, part: usize) -> bool {
        let mut of = self.items.iter().filter(|i| i.part == part);
        let Some(first) = of.clone().next() else { return false };
        self.parts[part].choose && !self.parts[part].names && of.all(|i| i.file > 0 && !i.alone && i.place.is_empty() && i.state == State::Open && in_engine(&i.id) && gid_of(&i.id) == gid_of(&first.id))
    }
}

impl Book {
    fn files_of(&self, s: &Submission, i: &Item) -> Option<&List> {
        // Without their numbers they are not shown.
        let numbers = s.parts.get(i.part).map_or(0, |p| p.count);
        if s.holds_place(i) { self.shown.of(&i.id).filter(|l| most(l) <= numbers) } else { None }
    }

    /// Of these files that were read of torrents that wait in this submission some have no number yet.
    fn lacks_numbers(&self, id: &str, read: &[Known]) -> bool {
        let lacks = |s: &Submission, i: &Item| s.holds_place(i) && read.iter().any(|k| k.gid == i.id && s.parts[i.part].count < most(&k.files));
        self.submissions.iter().find(|s| s.id == id).is_some_and(|s| s.items.iter().any(|i| lacks(s, i)))
    }

    /// They get their numbers. True when some had none.
    fn give_numbers(&mut self, id: &str, read: &[Known]) -> bool {
        let Some(s) = self.submissions.iter_mut().find(|s| s.id == id) else { return false };
        let mut any = false;
        for k in read {
            for at in 0..s.items.len() {
                if s.items[at].id == k.gid && s.holds_place(&s.items[at]) {
                    any |= s.arrange(at, most(&k.files));
                }
            }
        }
        any
    }

    /// What stands under each number of a submission, in their order: the place of its row, and of a torrent that waits the file. A number that
    /// was given out once never means another file.
    pub(super) fn numbered<'a>(&'a self, s: &Submission) -> Vec<(usize, usize, Option<&'a File>)> {
        let mut all = Vec::new();
        for (at, i) in s.items.iter().enumerate() {
            match self.files_of(s, i) {
                Some(l) => all.extend(l.iter().map(|f| (s.parts[i.part].from + f.0 - 1, at, Some(f)))),
                None => all.push((s.number(at), at, None)),
            }
        }
        all.sort_by_key(|(n, ..)| *n);
        all
    }

    /// The places of the rows these numbers mean, and the numbers of files that are only shown: they are nothing by themselves until they are
    /// chosen. All files of a torrent are its row. Else the refusal: a number that is not there, or a torrent whose files are not known or could
    /// not be read, where its row's number may stand for one of them (#769).
    pub(super) fn meant(&self, id: &str, files: &[usize]) -> Result<(Vec<usize>, Vec<usize>), Value> {
        if files.is_empty() {
            return Ok(Default::default());
        }
        let Some(s) = self.submissions.iter().find(|s| s.id == id) else { return Err(refused("unknown_submission", "Pathweft has no such submission.")) };
        let all: HashMap<usize, (usize, bool)> = self.numbered(s).into_iter().map(|(n, at, file)| (n, (at, file.is_some()))).collect();
        let unread = |at: usize| s.stands_for_files(&s.items[at]);
        let (mut rows, mut only_shown) = (Vec::new(), Vec::new());
        let mut inside: BTreeMap<usize, Vec<usize>> = BTreeMap::new();
        for n in files.iter().copied().collect::<BTreeSet<_>>() {
            match all.get(&n) {
                Some((at, true)) => inside.entry(*at).or_default().push(n),
                Some((at, false)) if !unread(*at) => rows.push(*at),
                Some(_) => return Err(refused("not_ready", UNREAD)),
                None if all.values().any(|(at, file)| !file && unread(*at)) => return Err(refused("not_ready", UNREAD)),
                None if s.parts.iter().any(|p| p.has(n)) => return Err(refused("unknown_submission", &format!("File {n} was not chosen."))),
                None => return Err(refused("unknown_submission", &format!("The submission has no file of the number {n}."))),
            }
        }
        for (at, numbers) in inside {
            if self.files_of(s, &s.items[at]).is_some_and(|l| l.len() == numbers.len()) { rows.push(at) } else { only_shown.extend(numbers) }
        }
        Ok((rows, only_shown))
    }

    pub(super) fn view(&self, s: &Submission, lives: &HashMap<String, Live>) -> Value {
        let mut states = Vec::new();
        let files: Vec<Value> = self.numbered(s).into_iter().map(|(number, at, inside)| {
            let i = &s.items[at];
            let live = lives.get(&i.id);
            let exact = s.parts.get(i.part).filter(|p| p.choose).and_then(|p| p.torrent_select.as_ref());
            let paused = live.is_some_and(|l| l.state == "paused");
            let recovery = live.and_then(|l| l.phase).filter(|phase| matches!(*phase, "remote_missing" | "remote_recovered"));
            let unread = recovery.is_none() && (paused || s.stands_by(i)) && inside.is_none() && s.holds_place(i);
            let state = match i.state {
                State::Uncertain if self.adding.as_deref() == Some(&s.id) => "waiting",
                State::Uncertain => "uncertain",
                State::Complete => "complete",
                State::Cancelled => "cancelled",
                State::Open | State::Failed if recovery.is_some() => live.map_or("paused", |l| l.state),
                State::Failed => "failed",
                State::Open if exact.is_some() && paused && live.is_some_and(|l| l.metadata_paused) => "paused",
                State::Open if exact.is_some() => "waiting",
                State::Open if unread => "waiting",
                State::Open if s.waits_now(i, live) => "choose_files",
                State::Open if s.stands_by(i) => "waiting",
                State::Open => live.map_or("waiting", |l| i.state_in(l)),
            };
            states.push(state);
            let error = if recovery.is_some() && state == "failed" { live.map_or("", |l| l.note.as_str()) } else if state == "waiting" || recovery.is_some() { "" } else { &i.error };
            let program_choice = state == "choose_files" && i.alone && i.torbox == Some(true);
            let note = if unread { Some("Its files are being read".into()) } else { live.and_then(|l| text(&l.note)).map(str::to_string) };
            let note = if program_choice {
                let choice = "Candidate file: waiting for the requesting program to choose with change/take; no desktop chooser";
                Some(note.map_or_else(|| choice.to_string(), |note| format!("{note}. {choice}")))
            } else { note };
            let mut told = json!({ "number": number, "url": i.url, "name": text(&i.name), "state": state, "size": (i.size > 0).then_some(i.size), "done": i.done,
                "speed": live.map_or(0, |l| l.speed), "path": text(&i.path), "error": text(error), "note": note,
                "retry_at": live.filter(|l| state == "waiting" && l.retry_at > 0).map(|l| l.retry_at), "with_account": live.is_some_and(|l| l.with_account) });
            if program_choice { told["choice_actor"] = json!("requesting_program"); }
            if let Some(phase) = recovery.or_else(|| live.filter(|_| state == "waiting" && !unread && !s.stands_by(i)).and_then(|l| l.phase)) {
                told["phase"] = json!(phase);
            }
            if let Some(p) = s.parts.get(i.part) {
                told["source"] = json!(p.source);
                // Of a link list the files are chosen by their numbers in the list.
                told["file"] = json!(if s.waits_for_choice(i) { Some(i.file).filter(|n| *n > 0) } else { i.number_inside() });
                told["list_file"] = json!((!i.place.is_empty()).then_some(i.file));
                told["torbox"] = json!(live.and_then(|l| l.torbox).or(i.torbox));
                told["download"] = json!(text(gid_of(&i.id)));
                told["torrent_path"] = json!(i.path_inside());
                told["priority"] = json!(live.and_then(|l| text(&l.priority)));
            }
            if let Some((file, name, size)) = inside {
                // The row has the path of the first file.
                let folder = self.files_of(s, i).and_then(|l| l.first()).and_then(|(_, first, _)| i.path.strip_suffix(&first.replace('/', "\\")));
                (told["file"], told["name"], told["size"], told["done"]) = (json!(file), json!(name), json!((*size > 0).then_some(size)), json!(0));
                told["path"] = json!(folder.map(|f| format!("{f}{}", name.replace('/', "\\"))));
                told["torrent_path"] = json!(name);
            }
            if let Some(exact) = exact {
                told["torrent_path"] = json!(exact.path);
                if state == "waiting" {
                    if told["phase"] != "recheck" {
                        told["phase"] = json!("verifying_torrent_path");
                        told["note"] = json!("Verifying selected torrent path");
                    }
                }
            }
            told
        }).collect();
        let state = ["uncertain", "needs_owner", "choose_files", "downloading", "waiting", "paused", "failed", "cancelled"].into_iter().find(|w| states.contains(w)).unwrap_or("complete");
        json!({ "id": s.id, "key": s.key, "program": s.program, "name": s.name, "folder": s.folder, "created": s.created, "state": state, "files": files })
    }

    /// The torrents in the engine that a submission still wants to choose from, also one it has paused itself: that is no reason to fetch all files.
    fn awaited(&self) -> BTreeSet<String> {
        let waits = |s: &Submission, i: &Item| !i.alone && i.place.is_empty() && matches!(i.state, State::Open | State::Failed) && in_engine(&i.id) && s.parts.get(i.part).is_some_and(|p| p.choose && !p.joined);
        self.submissions.iter().flat_map(|s| s.items.iter().filter(move |i| waits(s, i))).map(|i| gid_of(&i.id).to_string()).collect()
    }

    fn holds_place_of(&self, gid: &str) -> bool {
        self.submissions.iter().any(|s| s.items.iter().any(|i| i.id == gid && s.holds_place(i) && !s.stands_by(i)))
    }

    /// What is to be chosen from when this download waits: its link list, or itself.
    fn chosen_from(&self, gid: &str) -> String {
        let list = self.submissions.iter().find_map(|s| s.items.iter().find(|i| gid_of(&i.id) == gid && !i.place.is_empty() && s.waits_for_choice(i)).map(|i| lists::mark(&s.id, i.part)));
        list.unwrap_or_else(|| gid.into())
    }

    /// The link lists to choose from that the engine was not told of, as those of 1.1.297, with their downloads.
    fn lists_not_held(&self) -> Vec<(String, usize, HashSet<String>)> {
        let of = |s: &Submission, n: usize| -> HashSet<String> { s.items.iter().filter(|i| i.part == n && !i.place.is_empty() && i.state == State::Open && in_engine(&i.id)).map(|i| gid_of(&i.id).to_string()).collect() };
        let open = |p: &lists::Part| p.choose && !p.held && p.hand == Hand::Done;
        self.submissions.iter().flat_map(|s| s.parts.iter().enumerate().filter(|(_, p)| open(p)).map(move |(n, _)| (s.id.clone(), n, of(s, n)))).filter(|(.., ids)| !ids.is_empty()).collect()
    }

    /// The jobs for the files of a torrent that TorBox has and whose files are still to be chosen, each with its torrent. One that somebody
    /// else has fetched is no such job.
    fn torbox_waits(&self) -> HashMap<String, String> {
        let waits = |s: &Submission, i: &Item| i.alone && i.state == State::Open && i.id.starts_with("job-") && s.waits_for_choice(i);
        let wanted: HashSet<&str> = self.submissions.iter().flat_map(|s| s.items.iter().filter(move |i| i.alone && i.state != State::Cancelled && (i.shared || !s.waits_for_choice(i)))).map(|i| i.id.as_str()).collect();
        self.submissions.iter().flat_map(|s| s.items.iter().filter(move |i| waits(s, i)).map(move |i| (i.id.clone(), lists::mark(&s.id, i.part)))).filter(|(id, _)| !wanted.contains(id.as_str())).collect()
    }

    /// CHO-5: one row instead of one for each file. True when something changed. A submission whose rows are named by their places, by an open
    /// choice or while it is being added, has its turn after that (#779).
    pub(super) fn shorten(&mut self) -> bool {
        let (choices, adding) = (&self.choices, &self.adding);
        let mut any = false;
        for s in self.submissions.iter_mut().filter(|s| adding.as_ref() != Some(&s.id) && !choices.iter().any(|c| c.names_rows_of(&s.id))) {
            let whole: Vec<usize> = (0..s.parts.len()).filter(|n| s.has_all_rows(*n)).collect();
            if whole.is_empty() {
                continue;
            }
            // Their places change now, their numbers don't.
            for at in 0..s.items.len() {
                s.items[at].number = s.number(at);
            }
            for part in whole {
                let mut rows: Vec<(usize, usize)> = s.items.iter().filter(|i| i.part == part).map(|i| (i.file, i.number)).collect();
                rows.sort_unstable();
                // The rows of a second magnet stood between those of the first: such numbers are not used again.
                let from = Some(rows[0].1).filter(|from| rows.iter().all(|(file, n)| *n == from + file - 1)).unwrap_or(s.given() + 1);
                (s.parts[part].from, s.parts[part].count) = (from, rows[rows.len() - 1].0);
                let mut first = true;
                s.items.retain_mut(|i| {
                    if i.part != part {
                        return true;
                    }
                    if !std::mem::take(&mut first) {
                        return false;
                    }
                    (i.number, i.file, i.size, i.done, i.id) = (from, 0, 0, 0, gid_of(&i.id).to_string());
                    i.name.clear();
                    i.path.clear();
                    true
                });
                any = true;
            }
        }
        any
    }

    /// The first choice in a list of an earlier version, which had a row for each file: those at `never`, in their order and all of one link, were
    /// never chosen and go, as in a list of today. Their numbers stay taken, and a file that is chosen later has its old one (#787).
    pub(super) fn drop_unchosen(&mut self, id: &str, never: &[usize]) {
        let Some(s) = self.submissions.iter_mut().find(|s| s.id == id) else { return };
        let Some(part) = never.first().and_then(|at| s.items.get(*at)).map(|i| i.part) else { return };
        // Their places change now, their numbers don't.
        for at in 0..s.items.len() {
            s.items[at].number = s.number(at);
        }
        let mut rows: Vec<(usize, usize)> = s.items.iter().filter(|i| i.part == part && i.file > 0).map(|i| (i.file, i.number)).collect();
        rows.sort_unstable();
        if rows.len() <= never.len() {
            return; // nothing would stand for the link any more
        }
        let count = rows[rows.len() - 1].0;
        // Where file 1 is when they follow each other, and none of these numbers is another link's.
        let from = |rows: &[(usize, usize)], skip: usize| {
            let (file, n) = *rows.first()?;
            let from = (n + 1).checked_sub(file).filter(|from| *from > 0 && rows.iter().all(|(file, n)| *n + 1 == from + file))?;
            let mut range = from + skip..from + count;
            let others = s.items.iter().any(|i| i.part != part && range.contains(&i.number));
            (!others && !range.any(|n| s.parts.iter().enumerate().any(|(at, p)| at != part && p.has(n)))).then_some(from)
        };
        let (from, head) = match (from(&rows, 0), from(&rows[1..], 1)) {
            (Some(from), _) => (from, 0),
            (None, Some(from)) if rows[0].0 == 1 => (from, rows[0].1),
            // In no order: the rows keep theirs, and a file without one gets a new number.
            _ => (s.given() + 1, 0),
        };
        let p = &mut s.parts[part];
        (p.from, p.count, p.head) = (from, count, head);
        let mut at = 0;
        s.items.retain(|_| {
            at += 1;
            never.binary_search(&(at - 1)).is_err()
        });
        // Another choice that is still open names its rows by their places.
        self.choices.iter_mut().for_each(|c| c.rows_went(id, never));
    }

    /// One that waited runs: somebody started it by hand. The next round looks at it.
    pub(super) fn notice(&mut self, lives: &HashMap<String, Live>) {
        for s in &mut self.submissions {
            let parts: Vec<usize> = s.items.iter().filter(|i| s.holds_place(i) && !s.stands_by(i) && lives.get(&i.id).is_some_and(|l| l.state != "paused")).map(|i| i.part).collect();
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
        if p.joined {
            return (false, std::mem::take(&mut p.names));
        }
        let held = d["status"] == "paused";
        if p.names {
            p.names = !held;
            return (false, held);
        }
        if held || settling || d["pathweftChoose"] == "true" || !["active", "waiting", "complete"].contains(&d["status"].as_str().unwrap_or("")) {
            return (false, false);
        }
        // Somebody chose some of its files for himself.
        if d["pathweftFiles"]["selectedCount"].as_u64().is_some_and(|n| d["pathweftFiles"]["count"].as_u64() != Some(n)) {
            p.joined = true;
            return (false, true);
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

    /// Changes the submissions and choices and writes that down before anybody else can see it. After an error they are as they were. False from
    /// `change`: nothing is to be written.
    pub(super) fn commit(&self, change: impl FnOnce(&mut Book) -> bool) -> Result<MutexGuard<'_, Book>, String> {
        let mut b = self.book();
        let before = (b.submissions.clone(), b.choices.clone());
        if change(&mut b)
            && let Err(e) = write_json_atomic(&self.file, &*b)
        {
            tracing::warn!("{e}");
            (b.submissions, b.choices) = before;
            return Err(e);
        }
        Ok(b)
    }

    /// CHO-2: the jobs that are left alone when several downloads are resumed, each with its torrent.
    pub(in crate::links) fn torbox_waits(&self) -> HashMap<String, String> {
        self.book().torbox_waits()
    }
}

enum MetadataResume { Unpause, Retry }

/// The UI and the authoritative command recognize exactly the same metadata-only starts.
fn exact_metadata_resume(row: &Value, hold: Option<&str>) -> Option<MetadataResume> {
    if hold != Some("Verifying selected torrent path") || described(row) { return None }
    match row["status"].as_str() {
        Some("paused") => Some(MetadataResume::Unpause),
        Some("error") if crate::links::magnet_retry::is_unnamed(row) => Some(MetadataResume::Retry),
        _ => None,
    }
}

impl Links {
    /// Caller holds `programs.one` when using this to authorize a start or choice.
    /// A joined exact request does not own the other request's engine hold or files.
    pub(crate) fn automatic_torrent_holds(&self) -> BTreeMap<String, String> {
        let b = self.programs.book();
        b.submissions.iter().flat_map(|s| s.items.iter().filter_map(|i| {
            let p = s.parts.get(i.part)?;
            if !p.choose || p.joined || p.torrent_select.is_none() || !in_engine(&i.id) || !matches!(i.state, State::Open | State::Failed) {
                return None;
            }
            Some((gid_of(&i.id).to_owned(), if p.selection_failed { i.error.clone() } else { "Verifying selected torrent path".into() }))
        })).collect()
    }

    pub(crate) async fn visible_automatic_torrent_holds(&self) -> BTreeMap<String, String> {
        let mut holds = self.automatic_torrent_holds();
        if holds.is_empty() { return holds; }
        if let Ok(rows) = self.rpc.tell_waiting_all_keys(DESCRIBED).await {
            for row in &rows {
                if let Some(gid) = row["gid"].as_str().filter(|gid| exact_metadata_resume(row, holds.get(*gid).map(String::as_str)).is_some()) {
                    holds.remove(gid);
                }
            }
        }
        const RETRY_KEYS: &[&str] = &["gid", "status", "totalLength", "bittorrent", "pathweftChoose", "pathweftFiles"];
        if !holds.is_empty() && let Ok(rows) = self.rpc.tell_stopped_all_keys(RETRY_KEYS).await {
            for row in &rows {
                if let Some(gid) = row["gid"].as_str().filter(|gid| exact_metadata_resume(row, holds.get(*gid).map(String::as_str)).is_some()) {
                    holds.remove(gid);
                }
            }
        }
        holds
    }

    pub(in crate::links) fn automatic_torrent_hold(&self, gid: &str) -> Option<String> {
        self.automatic_torrent_holds().remove(gid)
    }

    /// Only a live metadata fetch can be released without a validated member.
    /// `unpauseChosen` rechecks at the engine so a landing payload cannot race this read.
    pub(in crate::links) async fn resume_exact_metadata(&self, gid: &str, row: &Value) -> Result<Option<String>, String> {
        let hold = self.automatic_torrent_hold(gid);
        let resumed = match exact_metadata_resume(row, hold.as_deref()) {
            Some(MetadataResume::Unpause) if !self.rpc.unpause_chosen(gid).await.map_err(said)? => gid.to_owned(),
            Some(MetadataResume::Retry) => self.try_again(gid).await?,
            _ => return Ok(None),
        };
        drop(self.programs.commit(|b| {
            let mut changed = false;
            for s in &mut b.submissions {
                for i in s.items.iter_mut().filter(|i| (gid_of(&i.id) == gid || gid_of(&i.id) == resumed) && matches!(i.state, State::Open | State::Failed)) {
                    if let Some(p) = s.parts.get_mut(i.part).filter(|p| p.choose && !p.joined && p.torrent_select.is_some()) {
                        changed |= p.paused || i.paused;
                        p.paused = false;
                        i.paused = false;
                    }
                }
            }
            changed
        })?);
        Ok(Some(resumed))
    }

    /// A desktop-confirmed exact member; serializes against program take, then revalidates under the job store lock.
    pub async fn start_candidate(&self, id: &str, choice: &str) -> Result<(), String> {
        let _one = self.programs.one.lock().await;
        self.change_job_pause(Some(&[id.to_string()]), false, false, Some((id, choice))).map(|_| ())
    }

    /// Save exact owner demand before the release can reach the scheduler or survive a restart.
    pub(in crate::links) fn write_claimed_candidate(&self, store: &mut crate::links::Store, id: &str) -> Result<(), String> {
        let mut book = self.programs.book();
        let changed: Vec<_> = book.submissions.iter_mut().enumerate().flat_map(|(s, submission)| {
            submission.items.iter_mut().enumerate().filter_map(move |(i, item)| {
                if item.id != id || !item.alone || item.state == State::Cancelled || item.shared { return None; }
                item.shared = true;
                Some((s, i))
            })
        }).collect();
        if changed.is_empty() { return Err("The candidate's owner claim could not be recorded".into()); }
        let persist = |book: &Book| write_json_atomic(&self.programs.file, book);
        if let Err(e) = persist(&book) {
            for &(s, i) in &changed { book.submissions[s].items[i].shared = false; }
            return Err(e);
        }
        if let Err(e) = self.write(store) {
            for &(s, i) in &changed { book.submissions[s].items[i].shared = false; }
            if let Err(rollback) = persist(&book) {
                // The durable owner claim remains, but the caller rolls back the release and the job stays paused.
                for &(s, i) in &changed { book.submissions[s].items[i].shared = true; }
                tracing::warn!("Could not roll back paused candidate's owner claim: {rollback}");
            }
            return Err(e);
        }
        Ok(())
    }

    /// Reads the files of the torrents that wait in this submission, once for each torrent. They are shown when all are read and their numbers are
    /// written down, never before: after a restart such a number could be another file's (#770).
    pub(super) async fn read_files(&self, id: &str, rows: &[Value]) {
        let gids: Vec<String> = {
            let b = self.programs.book();
            b.submissions.iter().filter(|s| s.id == id).flat_map(|s| s.items.iter().filter(move |i| s.holds_place(i))).map(|i| i.id.clone()).collect()
        };
        let mut read: Vec<Known> = Vec::new();
        for gid in &gids {
            let Some(d) = rows.iter().find(|d| d["gid"] == gid.as_str() && described(d)) else { continue };
            let torrent = torrent(d).unwrap_or(gid);
            let shown = {
                let b = self.programs.book();
                b.shown.0.iter().find(|k| k.gid == *gid || k.torrent == torrent).map(|k| Arc::clone(&k.files))
            };
            let files = match shown.or_else(|| read.iter().find(|k| k.torrent == torrent).map(|k| Arc::clone(&k.files))) {
                Some(files) => files,
                None => {
                    let Ok(files) = self.rpc.call("aria2.getFiles", vec![json!(gid)]).await else { continue };
                    let mut row = d.clone();
                    row["files"] = files;
                    Arc::new(routes::named(&row))
                }
            };
            if !files.is_empty() {
                read.push(Known { gid: gid.clone(), torrent: torrent.into(), files });
            }
        }
        let lacks = self.programs.book().lacks_numbers(id, &read);
        let numbered = if lacks { self.programs.commit(|b| b.give_numbers(id, &read)) } else { Ok(self.programs.book()) };
        let Ok(mut b) = numbered else { return };
        for k in read {
            if b.shown.of(&k.gid).is_none() {
                b.shown.keep(k, &gids);
            }
        }
    }

    /// The engine holds this torrent until its files are chosen; its row says so.
    pub(super) async fn mark_waiting(&self, gid: &str) -> Result<(), CallError> {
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

    /// Resumes a download for anybody but the user who starts this one row: a torrent whose files are still to be chosen stays as it is, and that
    /// is true. The engine's answer decides (#766). The look before it only ever leaves one alone: a torrent that the engine knows as paused only.
    async fn resume_unless_waiting(&self, gid: &str) -> Result<bool, CallError> {
        if self.programs.awaits_choice(gid) {
            match self.rpc.call_checked("aria2.tellStatus", vec![json!(gid), json!(DESCRIBED)]).await {
                Ok(d) if d["status"] == "paused" && described(&d) => return Ok(true),
                Err(CallError::Uncertain(e)) => return Err(CallError::Uncertain(e)),
                _ => {}
            }
        }
        self.rpc.unpause_chosen(gid).await
    }

    /// The same, with the error for the user.
    pub(in crate::links) async fn resume_or_leave(&self, gid: &str) -> Result<bool, String> {
        self.resume_unless_waiting(gid).await.map_err(said)
    }

    /// #794: the downloads of a link list of an earlier version, which the engine only knows as paused, wait there for the choice. This is done
    /// once: one that is started by hand later is not held again.
    pub(super) async fn hold_lists(&self) -> Result<(), String> {
        let lists = self.programs.book().lists_not_held();
        if lists.is_empty() {
            return Ok(());
        }
        let rows = self.rpc.tell_waiting_all_keys(DESCRIBED).await.map_err(|_| UNTOLD)?;
        for (id, part, ids) in lists {
            for d in rows.iter().filter(|d| d["status"] == "paused" && d["pathweftChoose"] != "true") {
                let Some(gid) = d["gid"].as_str().filter(|g| ids.contains(*g)) else { continue };
                self.mark_waiting(gid).await.map_err(not_held)?;
            }
            // The engine writes first: noted here and not there, a cut would leave them paused only.
            self.rpc.save_session().await.map_err(|_| UNTOLD)?;
            drop(self.programs.commit(|b| b.part(&id, part).map(|(p, _)| p.held = true).is_some())?);
        }
        Ok(())
    }

    /// CHO-2: a torrent that a submission waits for and that the engine only knows as paused, as those of 1.1.296, waits there too before
    /// everything is started. An error when that is not certain of one of them.
    async fn keep_waiting(&self) -> Result<(), String> {
        self.hold_lists().await?;
        let waits = self.programs.book().awaited();
        if waits.is_empty() {
            return Ok(());
        }
        let rows = self.rpc.tell_waiting_all_keys(DESCRIBED).await.map_err(|_| UNTOLD)?;
        for d in rows.iter().filter(|d| d["status"] == "paused" && d["pathweftChoose"] != "true" && described(d)) {
            let Some(gid) = d["gid"].as_str().filter(|g| waits.contains(*g)) else { continue };
            self.mark_waiting(gid).await.map_err(not_held)?;
        }
        Ok(())
    }

    /// DL-34: Resume all: what is paused and what failed, but no torrent or link list whose files are still to be chosen (CHO-2). Gives what
    /// could not be started, with its name, and how many still wait for a choice; None when that could not be read after the start (#781).
    #[cfg(test)]
    pub async fn resume_all(&self) -> Result<(Vec<String>, Option<usize>), String> {
        self.resume_all_with_choices().await.map(|(errors, waiting, _)| (errors, waiting))
    }

    pub async fn resume_all_with_choices(&self) -> Result<(Vec<String>, Option<usize>, usize), String> {
        let mut errors = Vec::new();
        {
            // No choice is carried out between the look and the start.
            let _one = self.programs.one.lock().await;
            self.keep_waiting().await?;
            // Not the engine's either then: it may have one of those that stay paused already (#490).
            self.pause(None, false)?;
            errors.extend(self.store().saved_torbox_holds().into_iter().map(|(id, name)| {
                format!("{}: {}", if name.is_empty() { &id } else { &name }, Self::SAVED_TORBOX_HOLD)
            }));
            let automatic = self.automatic_torrent_holds();
            if automatic.is_empty() {
                self.rpc.call_checked("aria2.unpauseAll", vec![]).await.map_err(|e| match e {
                    CallError::Rejected(m) => plain_error(&m),
                    CallError::Uncertain(_) => "The engine's answer was lost; look at the list".into(),
                })?;
            } else {
                let rows = self.rpc.tell_waiting_all_keys(DESCRIBED).await?;
                for row in rows.iter().filter(|d| d["status"] == "paused") {
                    let Some(gid) = row["gid"].as_str() else { continue };
                    if automatic.contains_key(gid) {
                        if let Err(e) = self.resume_exact_metadata(gid, row).await { errors.push(e); }
                    } else if let Err(e) = self.resume_unless_waiting(gid).await {
                        errors.push(said(e));
                    }
                }
            }
        }
        // The paused ones run by now: an error for the whole would hide that (#792).
        let stopped = self.rpc.tell_stopped_all_keys(&["gid", "status", "pathweftFiles"]).await.unwrap_or_else(|_| {
            errors.push(FAILED_UNREAD.into());
            Vec::new()
        });
        let _one = self.programs.one.lock().await;
        let taken: HashSet<String> = { let s = self.store(); s.replaced.iter().chain(s.in_moves()).chain(s.adding()).cloned().collect() };
        for d in stopped.iter().filter(|d| d["status"] == "error" && !taken.contains(d["gid"].as_str().unwrap_or(""))) {
            let gid = d["gid"].as_str().unwrap_or("");
            if self.automatic_torrent_hold(gid).is_some() {
                match self.rpc.tell_status(gid).await {
                    Ok(row) => { if let Err(e) = self.resume_exact_metadata(gid, &row).await { errors.push(e); } }
                    Err(e) => errors.push(e),
                }
                continue;
            }
            if let Err(e) = self.try_again(gid).await {
                let path = crate::rpc_client::first_file(d)["path"].as_str().unwrap_or("");
                let name = Path::new(path).file_name().and_then(|n| n.to_str()).unwrap_or("A download");
                errors.push(format!("{name}: {e}"));
            }
        }
        let _ = self.rpc.save_session().await;
        let saved = self.store().saved_torbox_holds();
        let mut waiting: HashSet<String> = self.programs.torbox_waits().into_iter()
            .filter(|(id, _)| !saved.contains_key(id)).map(|(_, from)| from).collect();
        let program_waiting = waiting.len();
        Ok((errors, self.wait_for_choice().await.ok().map(|here| {
            waiting.extend(here.into_iter().map(|(_, from)| from));
            waiting.len()
        }), program_waiting))
    }

    /// CHO-2: Resume of several that were named: as `resume` for each, but a torrent whose files are still to be chosen is left alone (#766).
    /// `errors` by id, `waiting` torrents and the ids that were `left` for them, and `ids` that are new.
    pub async fn resume_many(&self, ids: &[String]) -> Result<Value, String> {
        let (jobs, rows): (Vec<String>, Vec<String>) = ids.iter().cloned().partition(|id| id.starts_with("job-"));
        let (mut errors, mut left, mut torrents, mut others) = (Vec::new(), Vec::new(), HashSet::new(), Vec::new());
        let mut fail = |id: &str, message: String| errors.push(json!({ "id": id, "message": message }));
        {
            // No choice is carried out meanwhile.
            let _one = self.programs.one.lock().await;
            let (changed, waits) = if jobs.is_empty() { Default::default() } else { self.pause_these(Some(&jobs), false, true)? };
            let saved = self.store().saved_torbox_holds();
            for id in jobs {
                if saved.contains_key(&id) {
                    fail(&id, Self::SAVED_TORBOX_HOLD.into());
                } else if let Some(torrent) = waits.get(&id) {
                    torrents.insert(torrent.clone());
                    left.push(id);
                } else if !changed.contains(&id) {
                    fail(&id, "It is no longer in the list as it was; look at the list again".into());
                }
            }
            for id in rows {
                let file = crate::links::torrent_files::FileId::parse(&id);
                let gid = file.as_ref().map_or(id.as_str(), |f| f.gid.as_str());
                if self.automatic_torrent_hold(gid).is_some() {
                    if file.is_none() {
                        others.push(id);
                    } else {
                        torrents.insert(self.programs.book().chosen_from(gid));
                        left.push(id);
                    }
                    continue;
                }
                match self.resume_unless_waiting(&id).await {
                    Ok(true) => {
                        torrents.insert(self.programs.book().chosen_from(&id));
                        left.push(id);
                    }
                    Ok(false) => self.started_by_hand(&id),
                    Err(CallError::Rejected(_)) => others.push(id), // it has ended
                    Err(e) => fail(&id, said(e)),
                }
            }
        }
        let mut new = serde_json::Map::new();
        for id in others {
            self.started_by_hand(&id);
            match self.resume_row(&id, false).await {
                Ok((_, true)) => {
                    torrents.insert(self.programs.book().chosen_from(&id));
                    left.push(id);
                }
                Ok((now, _)) if now != id => {
                    new.insert(id, json!(now));
                }
                Ok(_) => {}
                Err(e) => fail(&id, e),
            }
        }
        let _ = self.rpc.save_session().await;
        Ok(json!({ "errors": errors, "waiting": torrents.len(), "left": left, "ids": new }))
    }
}

#[cfg(test)]
mod tests;
