//! What a request of a program reaches beside its own submission (docs/DOWNLOADS-PARITY.md, Contract 6): the downloads behind its files, which of
//! them somebody else uses too, and which of the list are the program's own.

use super::*;
use crate::links::Job;
use crate::options::{check_options, not_for_a_download};
use serde_json::Map;
use std::collections::BTreeMap;

/// Of a job that TorBox or a site still works on these say where it goes; they are no options of a person.
const FIXED: [&str; 2] = ["out", "dir"];

impl Book {
    /// A submission has this download, whatever became of it.
    fn knows(&self, id: &str) -> bool {
        self.submissions.iter().flat_map(|s| &s.items).any(|i| gid_of(&i.id) == gid_of(id) && i.state != State::Cancelled)
    }

    /// The owner has this download too. Who still waits to choose from it waits on.
    pub(super) fn share(&mut self, id: &str) -> bool {
        let mut any = self.wait_apart(id, "");
        for i in self.submissions.iter_mut().flat_map(|s| s.items.iter_mut()).filter(|i| gid_of(&i.id) == id && !i.shared) {
            (i.shared, any) = (true, true);
        }
        any
    }

    fn uses(&self, id: &str, but: &str) -> bool {
        let here = |i: &Item| gid_of(&i.id) == gid_of(id) && i.state != State::Cancelled;
        self.submissions.iter().any(|s| s.items.iter().any(|i| here(i) && (i.shared || s.id != but)))
    }

    /// Per file that was asked for: its download, whether all this submission has of it was asked for, which unfinished files of it were not,
    /// and whether another uses it. `apart`: a file of a torrent that is this submission's alone, so nobody else notices what is done to it.
    /// `his`: the files that the owner chose himself.
    fn downloads(&self, id: &str, files: &[usize], his: &HashSet<String>) -> Option<Value> {
        let s = self.submissions.iter().find(|s| s.id == id)?;
        let named: HashSet<usize> = files.iter().copied().collect();
        let asked = |n: usize| files.is_empty() || named.contains(&n);
        let there = |i: &Item| !i.id.is_empty() && i.state != State::Cancelled;
        let mut unchosen: BTreeMap<usize, Vec<usize>> = BTreeMap::new();
        for (n, at, _) in self.numbered(s).into_iter().filter(|(_, _, file)| file.is_some()) {
            unchosen.entry(at).or_default().push(n);
        }
        let rows: Vec<usize> = (0..s.items.len()).filter(|at| named.contains(&s.number(*at))).collect();
        let mut list: Vec<Value> = s.items.iter().enumerate().filter(|(at, i)| asked(s.number(*at)) && there(i) && !unchosen.contains_key(at)).map(|(at, i)| {
            let whole = s.items.iter().enumerate().all(|(m, o)| gid_of(&o.id) != gid_of(&i.id) || asked(s.number(m)) || o.state == State::Cancelled);
            let mut told = json!({ "number": s.number(at), "id": gid_of(&i.id), "whole": whole, "with": others(s, at, &rows), "shared": self.uses(&i.id, id) });
            if let Some(n) = index_of(&i.id) {
                told["file"] = json!(n);
            }
            if index_of(&i.id).is_some() && !self.others(&i.id, id).0 && !his.contains(&i.id) {
                told["apart"] = json!(true);
            }
            told
        }).collect();
        // Files that are only shown are one download, by all of their numbers. A few of the others say enough.
        for (at, numbers) in unchosen {
            let (of, left): (Vec<usize>, Vec<usize>) = numbers.into_iter().partition(|n| asked(*n));
            let (gid, shared) = (&s.items[at].id, self.uses(&s.items[at].id, id));
            list.extend(of.iter().map(|n| json!({ "number": n, "id": gid, "whole": left.is_empty(), "with": left[..left.len().min(10)], "shared": shared })));
        }
        Some(json!({ "downloads": list, "own": self.own(|o| o.id == id || !s.program.is_empty() && o.program == s.program) }))
    }

    fn there(&self) -> impl Iterator<Item = (&Submission, &Item)> {
        self.submissions.iter().flat_map(|s| s.items.iter().map(move |i| (s, i))).filter(|(_, i)| !i.id.is_empty() && i.state != State::Cancelled)
    }

    /// The downloads of these submissions that nobody else has a hand in.
    fn own(&self, of: impl Fn(&Submission) -> bool) -> Vec<&str> {
        let mut all: BTreeMap<&str, bool> = BTreeMap::new();
        for (s, i) in self.there() {
            *all.entry(gid_of(&i.id)).or_insert(true) &= !i.shared && of(s);
        }
        all.into_iter().filter(|(_, own)| *own).map(|(id, _)| id).collect()
    }

    /// The downloads that the owner and a submission have, or several submissions, also of one program: their files stay.
    fn shared(&self) -> Vec<&str> {
        let mut all: BTreeMap<&str, (&str, bool)> = BTreeMap::new();
        for (s, i) in self.there() {
            let (first, several) = all.entry(gid_of(&i.id)).or_insert((&s.id, false));
            *several |= i.shared || *first != s.id;
        }
        all.into_iter().filter(|(_, (_, several))| *several).map(|(id, _)| id).collect()
    }
}

/// The numbers of the unfinished files of this file's download that were not named; `rows`: the places of those that were. A download stops,
/// starts and takes limits as a whole.
fn others(s: &Submission, at: usize, rows: &[usize]) -> Vec<usize> {
    let open = |i: &Item| i.file > 0 && matches!(i.state, State::Open | State::Failed);
    let Some(one) = s.items.get(at).filter(|i| open(i) && !i.id.is_empty() && !rows.is_empty()) else { return Vec::new() };
    s.items.iter().enumerate().filter(|(n, i)| gid_of(&i.id) == gid_of(&one.id) && open(i) && !rows.contains(n)).map(|(n, _)| s.number(n)).collect()
}

/// Why a file cannot be paused or resumed by itself.
pub(super) fn not_alone(s: &Submission, at: usize, rows: &[usize], action: &str) -> Option<String> {
    let with = others(s, at, rows);
    let list = with.iter().map(usize::to_string).collect::<Vec<_>>().join(", ");
    let (word, them) = if with.len() == 1 { ("file", "it") } else { ("files", "them") };
    (!with.is_empty()).then(|| format!("It shares its download with {word} {list}, which would {} too. Name {them} as well, or choose the files with \"take\".", if action == "pause" { "stop" } else { "start" }))
}

impl Programs {
    pub(in crate::links) fn knows(&self, id: &str) -> bool {
        self.book().knows(id)
    }

    /// Somebody else has this download too: the owner, or another submission.
    pub(super) fn uses(&self, id: &str, but: &str) -> bool {
        self.book().uses(id, but)
    }

    /// The download is not a submission's alone any more: the owner added the same file, or had it before.
    pub(in crate::links) fn share(&self, id: &str) {
        let changed = self.book().share(id);
        if changed {
            let _ = self.save();
        }
    }
}

impl Links {
    /// The files of torrents of a submission that the owner chose himself too; all of a download that cannot be asked.
    async fn chosen_by_him(&self, id: &str) -> HashSet<String> {
        let ids: HashSet<String> = self.programs.book().submissions.iter().filter(|s| s.id == id).flat_map(|s| &s.items).filter(|i| index_of(&i.id).is_some() && i.state != State::Cancelled).map(|i| i.id.clone()).collect();
        let mut his = HashSet::new();
        for gid in ids.iter().map(|id| gid_of(id)).collect::<HashSet<_>>() {
            match self.torrent_files(gid).await {
                Ok(files) => his.extend(files.into_iter().filter(|f| f.own).map(|f| file_id(gid, f.index))),
                Err(_) => his.extend(ids.iter().filter(|id| gid_of(id) == gid).cloned()),
            }
        }
        his
    }

    pub async fn program_downloads(&self, id: &str, files: &[usize]) -> Result<Value, String> {
        if !files.is_empty() {
            let _one = self.programs.one.lock().await;
            self.name_files().await; // a number means a file once these are known (#769)
        }
        // As they are now: one that is gone is not given.
        self.look_at(Some(id), true).await?;
        let his = self.chosen_by_him(id).await;
        let _lists = self.store();
        let b = self.programs.book();
        if let Err(why) = b.meant(id, files) {
            return Ok(why);
        }
        Ok(b.downloads(id, files, &his).unwrap_or_else(|| refused("unknown_submission", "Pathweft has no such submission.")))
    }

    /// PROG-21: which of the whole list are this program's own, and which more than one submission or the owner has.
    pub async fn program_own(&self, program: &str) -> Result<Value, String> {
        self.look_at(None, true).await?;
        let _lists = self.store();
        let book = self.programs.book();
        // One without a key has none: its submissions say nothing of who sent them.
        Ok(json!({ "downloads": [], "own": if program.is_empty() { Vec::new() } else { book.own(|s| s.program == program) }, "shared": book.shared() }))
    }

    /// PROG-19: these downloads were taken off the list for the program, and what they had written was `deleted` or stays. They do not read as
    /// removed by somebody else; a whole file that stays is still complete.
    pub async fn program_deleted(&self, id: &str, files: &[usize], deleted: bool) -> Result<Value, String> {
        {
            let mut b = self.programs.book();
            // They are gone already: also of a torrent whose files cannot be read any more its row says so.
            let rows = b.meant(id, files).map(|(rows, _)| rows).unwrap_or_else(|_| {
                b.submissions.iter().filter(|s| s.id == id).flat_map(|s| (0..s.items.len()).filter(move |at| files.contains(&s.number(*at)))).collect()
            });
            let items = b.submissions.iter_mut().find(|s| s.id == id).map(|s| &mut s.items).into_iter().flatten().enumerate();
            for (_, i) in items.filter(|(at, i)| rows.contains(at) && (deleted || i.state != State::Complete)) {
                i.state = State::Cancelled;
                i.error = if deleted { "Its files were deleted".into() } else { String::new() };
                if deleted {
                    i.done = 0;
                }
            }
        }
        self.programs.save()?;
        self.after_change(id).await
    }

    /// The options a waiting job hands over with its file; with `change` these are set first. One the engine would refuse changes nothing (#791).
    pub fn job_options(&self, id: &str, change: Option<&Map<String, Value>>) -> Result<Value, String> {
        if let Some(change) = change {
            refuse(change)?;
        }
        let mut s = self.store();
        let Some(at) = s.jobs.iter().position(|j| j.id == id && j.step != Step::Adding) else { return Err("It is being handed over this moment; try again".into()) };
        if let Some(change) = change {
            let before = s.jobs[at].options.clone();
            merge(&mut s.jobs[at], change);
            if let Err(e) = self.write(&mut s) {
                s.jobs[at].options = before;
                return Err(e);
            }
        }
        Ok(json!(s.jobs[at].options))
    }
}

/// An empty value takes the option away, also where the option itself cannot be empty.
fn is_empty(value: &Value) -> bool {
    value.is_null() || value.as_str() == Some("")
}

fn writable(change: &Map<String, Value>) -> impl Iterator<Item = (&String, &Value)> {
    change.iter().filter(|(name, _)| !FIXED.contains(&name.as_str()))
}

fn refuse(change: &Map<String, Value>) -> Result<(), String> {
    let (gone, set): (Vec<_>, Vec<_>) = writable(change).partition(|(_, value)| is_empty(value));
    let set = set.into_iter().map(|(name, value)| (name.clone(), value.clone())).collect();
    let mut wrong = check_options(&set, "download");
    wrong.extend(gone.into_iter().filter_map(|(name, _)| Some((name.clone(), not_for_a_download(name)?))));
    if wrong.is_empty() {
        return Ok(());
    }
    Err(wrong.iter().map(|(name, why)| format!("{name}: {why}")).collect::<Vec<_>>().join("\n"))
}

fn merge(job: &mut Job, change: &Map<String, Value>) {
    for (name, value) in writable(change) {
        // An empty text can be a value too, such as no referrer in place of the site's.
        if is_empty(value) && !check_options(&Map::from_iter([(name.clone(), value.clone())]), "download").is_empty() {
            job.options.remove(name);
        } else {
            job.options.insert(name.clone(), value.clone());
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn book(of: &[(&str, &[&str])]) -> Book {
        let mut b = Book::default();
        for (program, ids) in of {
            let o = Order { program: program.to_string(), name: "Example".into(), key: format!("k{}", b.submissions.len()), ..Default::default() };
            let id = b.begin(o, &vec![Found::default(); ids.len()]);
            b.added(&id, &ids.iter().enumerate().map(|(n, i)| (n, i.to_string())).collect::<Vec<_>>(), &[]);
        }
        b
    }

    #[test]
    fn what_another_uses_is_named_and_not_the_programs_own() {
        let mut b = book(&[("p1", &["a", "b", "b", "c"]), ("p2", &["c"]), ("p1", &["d"]), ("p1", &["d"])]);
        let id = b.submissions[0].id.clone();
        let told = |b: &Book, files: &[usize]| b.downloads(&id, files, &HashSet::new()).unwrap();
        let v = told(&b, &[1, 2, 4]);
        let rows: Vec<_> = v["downloads"].as_array().unwrap().iter().map(|d| (d["id"].as_str().unwrap(), d["whole"] == true, d["shared"] == true)).collect();
        // Of b only one of its two files was asked for; c belongs to another program as well.
        assert_eq!(rows, [("a", true, false), ("b", false, false), ("c", true, true)]);
        assert_eq!(v["own"], json!(["a", "b", "d"]));
        // Two submissions of one program are no two users.
        assert_eq!((b.own(|s| s.program == "p1"), b.own(|s| s.program == "p2"), b.shared()), (vec!["a", "b", "d"], vec![], vec!["c", "d"]));
        // The owner adds the file of a too.
        assert!(b.share("a") && !b.share("a"));
        let v = told(&b, &[1]);
        assert_eq!((v["downloads"][0]["shared"] == true, &v["own"]), (true, &json!(["b", "d"])));
        assert_eq!(b.shared(), ["a", "c", "d"]);
        b.submissions[1].items[0].state = State::Cancelled;
        assert_eq!(told(&b, &[4])["downloads"][0]["shared"], json!(false));
    }

    #[test]
    fn the_owners_download_stays_his_when_the_first_that_joined_lets_go() {
        let mut b = Book::default();
        let join = |b: &mut Book, key: &str, first: bool| {
            let id = b.begin(Order { program: key.into(), key: key.into(), ..Default::default() }, &[Found::default()]);
            if first {
                b.joined(&id, &[0]);
            }
            b.added(&id, &[(0, "his".into())], &[]);
            id
        };
        let one = join(&mut b, "p1", true);
        // While the first is there, the second only joins that.
        let alone = !b.knows("his");
        let two = join(&mut b, "p2", alone);
        assert!(!alone && b.uses("his", &one));
        b.submissions[0].items[0].state = State::Cancelled;
        // Also under another id, and after a restart.
        b.follow("his", "his-2");
        let b: Book = serde_json::from_str(&serde_json::to_string(&b).unwrap()).unwrap();
        assert!(b.uses("his-2", &two) && b.own(|s| s.program == "p2").is_empty());
    }

    #[tokio::test]
    async fn a_shared_download_is_left_alone_and_a_part_of_one_is_not_paused() {
        use crate::links::replacement::tests::{mock_rpc, test_links};
        let said: Arc<Mutex<Vec<String>>> = Arc::default();
        let noted = Arc::clone(&said);
        let (l, dir) = test_links(mock_rpc(move |method, params| {
            noted.lock().unwrap().push(method.to_string());
            json!({ "jsonrpc": "2.0", "id": "pathweft", "result": if method == "aria2.tellWaiting" && params[1] == 0 { json!([{ "gid": "a", "status": "waiting", "files": [] }, { "gid": "t", "status": "waiting", "files": [] }]) } else { json!([]) } })
        }).await);
        *l.programs.book() = book(&[("p1", &["a", "t", "t"]), ("p2", &["a"])]);
        let id = l.programs.book().submissions[0].id.clone();
        for (n, i) in l.programs.book().submissions[0].items[1..].iter_mut().enumerate() {
            i.file = n + 1;
        }
        // One of the two files of a torrent: the other is named and nothing stops.
        let v = l.program_change(&id, "pause", &[2]).await.unwrap();
        assert!(v["errors"][0]["number"] == 2 && v["errors"][0]["message"].as_str().unwrap().contains("file 3"));
        assert_eq!(l.program_downloads(&id, &[2]).await.unwrap()["downloads"][0]["with"], json!([3]));
        // The other program goes on with what this one gives up.
        let v = l.program_change(&id, "cancel", &[1]).await.unwrap();
        assert_eq!((v["submission"]["files"][0]["state"].as_str(), v["errors"].as_array().map(Vec::len)), (Some("cancelled"), Some(0)));
        assert!(said.lock().unwrap().iter().all(|m| m != "aria2.pause" && m != "aria2.remove"));
        l.program_change(&id, "pause", &[2, 3]).await.unwrap();
        assert_eq!(said.lock().unwrap().iter().filter(|m| *m == "aria2.pause").count(), 1);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn a_download_that_fails_while_it_is_cancelled_goes() {
        use crate::links::replacement::tests::{mock_rpc, test_links};
        // It fails with the removal, or the engine refuses for another reason.
        for fails in [true, false] {
            let said: Arc<Mutex<Vec<String>>> = Arc::default();
            let noted = Arc::clone(&said);
            let (l, dir) = test_links(mock_rpc(move |method, params| {
                let mut said = noted.lock().unwrap();
                said.push(method.to_string());
                let status = if fails && said.iter().any(|m| m == "aria2.remove") { "error" } else { "active" };
                let row = json!({ "gid": "a", "status": status, "files": [] });
                match method {
                    "aria2.remove" => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": "GID a not found" } }),
                    "aria2.tellStatus" => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": row }),
                    "aria2.tellActive" if status == "active" => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [row] }),
                    "aria2.tellStopped" if status == "error" && params[1] == 0 => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [row] }),
                    "aria2.removeDownloadResult" | "aria2.saveSession" => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": "OK" }),
                    _ => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] }),
                }
            }).await);
            let sub = l.programs.with_file("a");
            let v = l.program_change(&sub, "cancel", &[1]).await.unwrap();
            assert_eq!((v["submission"]["files"][0]["state"] == "cancelled", v["errors"].as_array().map(Vec::len)), (fails, Some(usize::from(!fails))), "{v}");
            assert_eq!(said.lock().unwrap().iter().any(|m| m == "aria2.removeDownloadResult"), fails);
            let _ = std::fs::remove_dir_all(&dir);
        }
    }

    #[tokio::test]
    async fn an_option_the_engine_would_refuse_leaves_the_job_as_it_was() {
        use crate::links::replacement::tests::{mock_rpc, test_links};
        let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
        let mut job = crate::links::hand_over_tests::job(&[]);
        job.options = Map::from_iter([("max-download-limit".into(), json!("5")), ("referer".into(), json!("https://a.example/"))]);
        l.store().jobs.push(job);
        let change = |v: Value| l.job_options("job-1", v.as_object());
        let before = l.job_options("job-1", None).unwrap();
        for (wrong, name) in [
            (json!({ "referer": "https://b.example/", "max-download-limit": "fast" }), "max-download-limit"),
            (json!({ "referer": "https://b.example/", "all-proxy": "http://127.0.0.1:1" }), "all-proxy"),
            (json!({ "referer": "", "no-such-option": "" }), "no-such-option"),
        ] {
            assert!(change(wrong).unwrap_err().starts_with(&format!("{name}: ")));
            assert_eq!(l.job_options("job-1", None).unwrap(), before);
        }
        // Its folder and name are nobody's to change here, and no fault.
        assert_eq!(change(json!({ "dir": "D:/Other", "out": "x", "split": "3" })).unwrap(), json!({ "max-download-limit": "5", "referer": "https://a.example/", "split": "3" }));
        // Taken away: one that cannot be empty is gone, the other is none.
        assert_eq!(change(json!({ "max-download-limit": "", "referer": "", "split": null })).unwrap(), json!({ "referer": "" }));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn deleted_files_say_so() {
        use crate::links::replacement::tests::{mock_rpc, test_links};
        let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
        let sub = l.programs.with_file("a");
        let v = l.program_deleted(&sub, &[1], true).await.unwrap();
        assert_eq!((v["submission"]["files"][0]["state"].as_str(), v["submission"]["files"][0]["error"].as_str()), (Some("cancelled"), Some("Its files were deleted")));
        let _ = std::fs::remove_dir_all(&dir);
    }
}
