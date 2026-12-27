//! What a request of a program reaches beside its own submission (docs/DOWNLOADS-PARITY.md, Contract 6): the downloads behind its files, which of
//! them somebody else uses too, and which of the list are the program's own.

use super::*;
use crate::links::Job;
use serde_json::Map;

/// Of a job that TorBox or a site still works on these say where it goes; they are no options of a person.
const FIXED: [&str; 2] = ["out", "dir"];

impl Book {
    /// A submission has this download, whatever became of it.
    fn knows(&self, id: &str) -> bool {
        self.submissions.iter().flat_map(|s| &s.items).any(|i| i.id == id && i.state != State::Cancelled)
    }

    fn share(&mut self, id: &str) -> bool {
        let mut any = false;
        for i in self.submissions.iter_mut().flat_map(|s| s.items.iter_mut()).filter(|i| i.id == id && !i.shared) {
            (i.shared, any) = (true, true);
        }
        any
    }

    fn uses(&self, id: &str, but: &str) -> bool {
        let here = |i: &Item| i.id == id && i.state != State::Cancelled;
        self.submissions.iter().any(|s| s.items.iter().any(|i| here(i) && (i.shared || s.id != but)))
    }

    /// Per file that was asked for: its download, whether all this submission has of it was asked for, and whether another uses it.
    fn downloads(&self, id: &str, files: &[usize]) -> Option<Value> {
        let s = self.submissions.iter().find(|s| s.id == id)?;
        let asked = |n: usize| files.is_empty() || files.contains(&(n + 1));
        let there = |i: &Item| !i.id.is_empty() && i.state != State::Cancelled;
        let list: Vec<Value> = s.items.iter().enumerate().filter(|(n, i)| asked(*n) && there(i)).map(|(n, i)| {
            let whole = s.items.iter().enumerate().all(|(m, o)| o.id != i.id || asked(m) || o.state == State::Cancelled);
            json!({ "number": n + 1, "id": i.id, "whole": whole, "shared": self.uses(&i.id, id) })
        }).collect();
        Some(json!({ "downloads": list, "own": self.own(|o| o.id == id || !s.program.is_empty() && o.program == s.program) }))
    }

    /// The downloads of these submissions that nobody else has a hand in.
    fn own(&self, of: impl Fn(&Submission) -> bool) -> Vec<&str> {
        let there = |i: &&Item| !i.id.is_empty() && i.state != State::Cancelled && !i.shared;
        let mut own: Vec<&str> = self.submissions.iter().filter(|s| of(s)).flat_map(|s| &s.items).filter(there).map(|i| i.id.as_str()).collect();
        own.sort_unstable();
        own.dedup();
        own
    }
}

impl Programs {
    pub(in crate::links) fn knows(&self, id: &str) -> bool {
        self.book().knows(id)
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
    pub async fn program_downloads(&self, id: &str, files: &[usize]) -> Result<Value, String> {
        // As they are now: one that is gone is not given.
        self.look_at(Some(id), true).await?;
        let _lists = self.store();
        Ok(self.programs.book().downloads(id, files).unwrap_or_else(|| refused("unknown_submission", "Pathweft has no such submission.")))
    }

    /// PROG-21: which of the whole list are this program's own.
    pub async fn program_own(&self, program: &str) -> Result<Value, String> {
        self.look_at(None, true).await?;
        let _lists = self.store();
        let book = self.programs.book();
        // One without a key has none: its submissions say nothing of who sent them.
        Ok(json!({ "downloads": [], "own": if program.is_empty() { Vec::new() } else { book.own(|s| s.program == program) } }))
    }

    /// PROG-19: these downloads were taken off the list for the program, and what they had written was `deleted` or stays. They do not read as
    /// removed by somebody else; a whole file that stays is still complete.
    pub async fn program_deleted(&self, id: &str, files: &[usize], deleted: bool) -> Result<Value, String> {
        {
            let mut b = self.programs.book();
            let items = b.submissions.iter_mut().find(|s| s.id == id).map(|s| &mut s.items).into_iter().flatten().enumerate();
            for (_, i) in items.filter(|(n, i)| files.contains(&(n + 1)) && (deleted || i.state != State::Complete)) {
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

    /// The options a waiting job hands over with its file; with `change` these are set first.
    pub fn job_options(&self, id: &str, change: Option<&Map<String, Value>>) -> Result<Value, String> {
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

fn merge(job: &mut Job, change: &Map<String, Value>) {
    for (name, value) in change.iter().filter(|(name, _)| !FIXED.contains(&name.as_str())) {
        job.options.insert(name.clone(), value.clone());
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
        let mut b = book(&[("p1", &["a", "b", "b", "c"]), ("p2", &["c"]), ("p1", &["d"])]);
        let id = b.submissions[0].id.clone();
        let told = |b: &Book, files: &[usize]| b.downloads(&id, files).unwrap();
        let v = told(&b, &[1, 2, 4]);
        let rows: Vec<_> = v["downloads"].as_array().unwrap().iter().map(|d| (d["id"].as_str().unwrap(), d["whole"] == true, d["shared"] == true)).collect();
        // Of b only one of its two files was asked for; c belongs to another program as well.
        assert_eq!(rows, [("a", true, false), ("b", false, false), ("c", true, true)]);
        assert_eq!(v["own"], json!(["a", "b", "c", "d"]));
        assert_eq!((b.own(|s| s.program == "p1"), b.own(|s| s.program == "p2")), (vec!["a", "b", "c", "d"], vec!["c"]));
        // The owner adds the file of a too.
        assert!(b.share("a") && !b.share("a"));
        let v = told(&b, &[1]);
        assert_eq!((v["downloads"][0]["shared"] == true, &v["own"]), (true, &json!(["b", "c", "d"])));
        b.submissions[1].items[0].state = State::Cancelled;
        assert_eq!(told(&b, &[4])["downloads"][0]["shared"], json!(false));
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
