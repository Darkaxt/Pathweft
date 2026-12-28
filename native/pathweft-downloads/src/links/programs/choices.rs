//! A choice of files inside one download stands in two places: the engine's session and the submission (docs/DOWNLOADS-PARITY.md, Contracts 2
//! and 3). It is written down with the submission before the engine is told, and the files read as chosen or cancelled only once the engine has
//! it in its session. A cut or a lost answer in between leaves the note, and the next round carries it out.

use super::*;

const LATER: &str = "It is not known yet whether the engine took the choice of files; Pathweft goes on with it. Ask for the state";
const BUSY: &str = "An earlier choice of its files is still being carried out; ask for the state and try again";

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub(super) struct Choice {
    gid: String,
    /// The files that are fetched from now on, as the engine numbers them.
    list: String,
    then: Then,
    /// It was let go in this run: a pause since then stays one.
    #[serde(skip)]
    went: bool,
}

/// What the submission says once the engine has it.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
enum Then {
    /// These files of a link, of those that its torrent has; `start`: it only waited for them.
    Take { part: usize, files: Vec<usize>, there: Vec<(usize, String, u64)>, start: bool },
    /// The file at this place of the submission goes out.
    Cancel { at: usize },
}

impl Choice {
    pub(super) fn take(gid: &str, part: usize, files: &[usize], there: &[(usize, String, u64)], start: bool) -> Self {
        let list = files.iter().map(usize::to_string).collect::<Vec<_>>().join(",");
        Self { gid: gid.into(), list, then: Then::Take { part, files: files.into(), there: there.into(), start }, went: false }
    }

    pub(super) fn without(gid: &str, at: usize, left: &[usize]) -> Self {
        Self { gid: gid.into(), list: left.iter().map(usize::to_string).collect::<Vec<_>>().join(","), then: Then::Cancel { at }, went: false }
    }

    /// Its download has another id now.
    pub(super) fn follow(&mut self, old: &str, new: &str) {
        if self.gid == old {
            self.gid = new.into();
        }
    }
}

impl Book {
    fn choice(&mut self, id: &str) -> Option<&mut Option<Choice>> {
        self.submissions.iter_mut().find(|s| s.id == id).map(|s| &mut s.choice)
    }

    fn settle(&mut self, id: &str) {
        let Some(c) = self.choice(id).and_then(Option::take) else { return };
        match c.then {
            Then::Take { part, files, there, .. } => self.chosen(id, part, &files, Some(&there)),
            Then::Cancel { at } => {
                let of = self.submissions.iter_mut().find(|s| s.id == id).and_then(|s| s.items.get_mut(at));
                if let Some(i) = of.filter(|i| i.id == c.gid && i.state != State::Complete) {
                    i.state = State::Cancelled;
                    i.error.clear();
                }
            }
        }
    }
}

impl Links {
    /// Writes the choice down and carries it out. After an error the submission is as it was, or the note is there and a later round goes on.
    pub(super) async fn choose(&self, id: &str, choice: Choice) -> Result<(), String> {
        {
            let mut b = self.programs.book();
            let place = b.choice(id).ok_or("Pathweft has no such submission")?;
            if place.is_some() {
                return Err(BUSY.into());
            }
            *place = Some(choice);
        }
        if self.programs.save().is_err() {
            if let Some(place) = self.programs.book().choice(id) {
                *place = None;
            }
            return Err("Pathweft could not write its files; nothing was changed".into());
        }
        self.settle_choice(id).await
    }

    /// Carries out what is written down for this submission, if anything.
    pub(super) async fn settle_choice(&self, id: &str) -> Result<(), String> {
        let Some(c) = self.programs.book().choice(id).and_then(|c| c.clone()) else { return Ok(()) };
        match self.select(&c.gid, &c.list).await {
            Ok(()) => {}
            Err(CallError::Rejected(e)) => {
                // Under another id by now, that one is asked in the next round.
                let dropped = self.programs.book().choice(id).is_some_and(|place| place.take_if(|now| now.gid == c.gid).is_some());
                if !dropped {
                    return Err(LATER.into());
                }
                let _ = self.programs.save();
                return Err(super::super::plain_error(&e));
            }
            Err(CallError::Uncertain(_)) => return Err(LATER.into()),
        }
        let mut went = Ok(());
        if matches!(c.then, Then::Take { start: true, .. }) && !c.went {
            went = self.go_on(&c.gid).await;
            if let Some(Some(now)) = self.programs.book().choice(id).filter(|_| went.is_ok()) {
                now.went = true;
            }
        }
        if self.rpc.save_session().await.is_err() {
            return Err(LATER.into());
        }
        {
            // Between two changes of an id, never during one.
            let _lists = self.store();
            self.programs.book().settle(id);
        }
        self.programs.save()?;
        went
    }

    /// The choices that a cut or a lost answer left half way.
    pub(super) async fn settle_choices(&self) {
        let open: Vec<String> = self.programs.book().submissions.iter().filter(|s| s.choice.is_some()).map(|s| s.id.clone()).collect();
        for id in open {
            let _ = self.settle_choice(&id).await;
        }
    }

    /// A download that was held goes on; one that runs already is left as it is.
    pub(super) async fn go_on(&self, id: &str) -> Result<(), String> {
        if id.starts_with("job-") {
            return self.pause_one(id, false).await;
        }
        if self.rpc.tell_status(id).await?["status"] == "paused" { self.engine_does("aria2.unpause", id).await } else { Ok(()) }
    }

    /// Which files of a download are fetched. The engine itself stops a running one for that, and it keeps its place.
    async fn select(&self, gid: &str, list: &str) -> Result<(), CallError> {
        if self.selected(gid).await? == list {
            return Ok(());
        }
        let change = json!({ "select-file": list, "pathweft-restart": "true" });
        match self.rpc.call_checked("aria2.changeOption", vec![json!(gid), change]).await {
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
        no_session: bool,
        /// The change is not taken and its answer is lost.
        deaf: bool,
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
                json!({ "gid": "t", "status": if t.held { "paused" } else { "active" }, "pathweftMark": "sub-x:0", "dir": "D:/Out", "totalLength": "12", "files": files })
            };
            match method {
                "aria2.tellStatus" => ok(row(&t)),
                "aria2.tellActive" => ok(json!([row(&t)])),
                "aria2.tellWaiting" | "aria2.tellStopped" => ok(json!([])),
                "aria2.getOption" => ok(json!({ "select-file": t.list })),
                "aria2.changeOption" if t.deaf => json!({}),
                "aria2.changeOption" => {
                    t.list = params[2]["select-file"].as_str().unwrap().into();
                    ok(json!("OK"))
                }
                "aria2.unpause" => {
                    t.held = false;
                    ok(json!("t"))
                }
                "aria2.saveSession" if t.no_session => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": "The disk is full" } }),
                _ => ok(json!("OK")),
            }
        }).await);
        {
            let mut b = l.programs.book();
            let o = Order { program: "p1".into(), name: "Example".into(), key: "k".into(), fingerprint: "f".into(), folder: "D:/Out".into() };
            let items = [1, 2].map(|n| Item { file: n, name: format!("{n}.bin"), size: 4, id: "t".into(), state: State::Open, ..Item::of(&Found::default()) });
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
        assert_eq!(states(&l), [(1, State::Open), (2, State::Cancelled), (3, State::Open)]);
        assert!(l.programs.book().submissions[0].choice.is_none() && !std::fs::read_to_string(&l.programs.file).unwrap().contains("choice"));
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
