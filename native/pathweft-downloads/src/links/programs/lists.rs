//! A torrent or a link list on its way from a program into the engine (docs/DOWNLOADS-PARITY.md, Contract 3). The engine starts what a list
//! holds before it answers with the ids, so it gets everything held and marked with the submission and the number of the link in it. The marked
//! rows are written down, and only then let go. After a cut the mark is looked for first: nothing starts unseen and nothing is added twice.

use super::super::engine::merge_plan_options;
use super::*;
use aria2_core::engine::metalink::to_request_group::MetalinkToRequestGroup;
use aria2_core::request::request_group::DownloadOptions;
use base64::Engine;

const NOT_ADDED: &str = "Pathweft was stopped before this was added; submit it again with another key";

/// How far a link of a submission is on its way into the engine.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub(super) enum Hand {
    /// Being given to the engine: after a cut it may be there already.
    Asked,
    /// Its downloads are written down and still held.
    Held,
    /// They were let go, or there was nothing to hold.
    #[default]
    Done,
}

/// One link of a submission.
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub(super) struct Part {
    pub(super) source: String,
    #[serde(default)]
    pub(super) hand: Hand,
    /// It stays paused once it is there.
    #[serde(default)]
    pub(super) paused: bool,
    /// Its files are not known yet: a magnet without its description.
    #[serde(default, skip_serializing_if = "no")]
    pub(super) names: bool,
    /// It waits until its files are chosen.
    #[serde(default, skip_serializing_if = "no")]
    pub(super) choose: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub(super) torrent_select: Option<crate::links::TorrentSelect>,
    #[serde(default, skip_serializing_if = "no")]
    pub(super) exact_upload: bool,
    #[serde(default, skip_serializing_if = "no")]
    pub(super) selection_failed: bool,
    /// Of a link list to choose from: the engine holds each of its downloads itself. One of an earlier version it only knows as paused.
    #[serde(default, skip_serializing_if = "no")]
    pub(super) held: bool,
    /// It goes to the head of the queue before any of it is let go.
    #[serde(default, skip_serializing_if = "no")]
    pub(super) first: bool,
    /// The numbers of a torrent's files that were to be chosen: file 1 has `from`, and so on for `count` files, chosen or not. 0: each row has its own.
    #[serde(default, skip_serializing_if = "none")]
    pub(super) from: usize,
    #[serde(default, skip_serializing_if = "none")]
    pub(super) count: usize,
    /// The number of file 1 when it stands apart from the others: two magnets of an earlier version. `from` is no number of this link then.
    #[serde(default, skip_serializing_if = "none")]
    pub(super) head: usize,
    /// By what its download is known when the engine lets it join another one and drops its mark (joined.rs).
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub(super) hashes: Vec<String>,
    /// The files that a magnet names, numbered from 1; none for all of them.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub(super) wanted: Vec<usize>,
    /// Its folder.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub(super) dir: String,
    /// Its files are known but for their places: they are chosen as soon as the description is there.
    #[serde(default, skip_serializing_if = "no")]
    pub(super) later: bool,
    /// Its download was there before, or others came to it: what that does now says nothing about this link.
    #[serde(default, skip_serializing_if = "no")]
    pub(super) joined: bool,
    /// The download is still to be told the places of its files.
    #[serde(default, skip_serializing_if = "no")]
    pub(super) place_due: bool,
    /// Its downloads were let go in this run; a pause since then stays one while that is written down.
    #[serde(skip)]
    pub(super) released: bool,
    /// This run gave it to the engine, whose answer may still be on its way.
    #[serde(skip)]
    pub(super) here: bool,
    /// It waited for a choice and was seen to run.
    #[serde(skip)]
    pub(super) started: bool,
}

impl Part {
    /// The number of this file in the submission.
    pub(super) fn number(&self, file: usize) -> Option<usize> {
        (1..=self.count).contains(&file).then(|| if file == 1 && self.head > 0 { self.head } else { self.from + file - 1 })
    }

    /// This number is one of its files', chosen or not.
    pub(super) fn has(&self, number: usize) -> bool {
        self.count > 0 && (self.head > 0 && number == self.head || (self.from + usize::from(self.head > 0)..self.from + self.count).contains(&number))
    }
}

/// A download that carries the mark of a link.
#[derive(Debug, Clone, PartialEq, Eq)]
struct Held {
    id: String,
    /// To be let go; not one that has its description and waits for a choice.
    waits: bool,
    /// It has a place in the queue.
    queued: bool,
    /// The files of the list it holds; none for a torrent, which holds all of its own.
    numbers: Vec<usize>,
}

pub(super) fn mark(submission: &str, part: usize) -> String {
    format!("{submission}:{part}")
}

/// The numbers behind a mark: "sub-1:0/2,3" of the mark "sub-1:0" has 2 and 3.
fn numbers(marked: &str, mark: &str) -> Option<Vec<usize>> {
    match marked.strip_prefix(mark)? {
        "" => Some(Vec::new()),
        rest => rest.strip_prefix('/')?.split(',').map(|n| n.parse().ok()).collect(),
    }
}

/// How many files of a list this download holds; 0 when it is no part of one.
pub(super) fn holds(d: &Value) -> usize {
    d["pathweftMark"].as_str().and_then(|m| m.split_once('/')).map_or(0, |(_, n)| n.split(',').count())
}

/// A row that only fetches the description of a torrent is a helper and no file.
fn marked(all: &[Value], mark: &str, gone: impl Fn(&str) -> bool) -> Vec<Held> {
    let mut rows: Vec<Held> = Vec::new();
    for d in all.iter().filter(|d| !d["belongsTo"].is_string()) {
        let (Some(id), Some(numbers)) = (d["gid"].as_str(), d["pathweftMark"].as_str().and_then(|m| numbers(m, mark))) else { continue };
        // One can stand in two of the engine's lists that were read one after the other.
        if !gone(id) && rows.iter().all(|r| r.id != id) {
            rows.push(Held { id: id.into(), waits: d["status"] == "paused" && d["pathweftChoose"] != "true", queued: d["status"] == "paused" || d["status"] == "waiting", numbers });
        }
    }
    rows
}

/// The files that were chosen of a list as the engine numbers them now. An error when it would give another file for a number.
pub(super) fn check_list(bytes: &[u8], engine: &HashMap<String, String>, upload: bool, shown: &[LinkFile], chosen: &[usize]) -> Result<(), (&'static str, String)> {
    let mut options = DownloadOptions::from_option_strings(engine);
    options.pathweft_no_torrents = !upload;
    let now = MetalinkToRequestGroup::new().selectable_files(bytes, &options).map_err(|e| ("not_added", format!("The link list cannot be read: {e}")))?;
    for n in chosen {
        let was = shown.iter().find(|f| f.index == *n).ok_or_else(|| ("not_in_list", format!("The link list has no file {n}.")))?;
        match now.iter().find(|(number, _)| number == n) {
            Some((_, f)) if f.name == was.path && f.size.unwrap_or(0) == was.size => {}
            None if !upload => return Err(("needs_upload", format!("{} comes only as a torrent, and this program may not upload.", was.path))),
            _ => return Err(("not_added", format!("The settings for link lists have changed: file {n} is no longer {}. Look at the list again.", was.path))),
        }
    }
    Ok(())
}

impl Book {
    pub(super) fn part(&mut self, id: &str, part: usize) -> Option<(&mut Part, Vec<&mut Item>)> {
        let s = self.submissions.iter_mut().find(|s| s.id == id)?;
        Some((s.parts.get_mut(part)?, s.items.iter_mut().filter(|i| i.part == part).collect()))
    }

    /// The marked rows become the files of this link. `last`: no more of them can come, so a file without one was not added.
    /// False when not all are there yet; nothing is written then.
    fn take_over(&mut self, id: &str, part: usize, rows: &[Held], last: bool) -> bool {
        let Some((p, items)) = self.part(id, part) else { return false };
        let of = |file: usize| rows.iter().find(|r| r.numbers.is_empty() || r.numbers.contains(&file));
        if !last && items.iter().any(|i| of(i.file).is_none()) {
            return false;
        }
        for i in items {
            match of(i.file) {
                Some(r) => {
                    (i.id, i.state, i.torbox) = (r.id.clone(), State::Open, Some(false));
                    i.error.clear();
                }
                None => (i.state, i.error) = (State::Failed, NOT_ADDED.into()),
            }
        }
        p.hand = if rows.is_empty() { Hand::Done } else { Hand::Held };
        true
    }

    pub(super) fn refuse(&mut self, id: &str, part: usize, why: &str) {
        let Some((p, items)) = self.part(id, part) else { return };
        (p.hand, p.later) = (Hand::Done, false);
        for i in items {
            (i.state, i.error) = (State::Failed, why.into());
        }
    }

    /// The links that are not all the way in.
    fn on_the_way(&self) -> Vec<(String, usize, Part)> {
        self.submissions.iter().flat_map(|s| s.parts.iter().enumerate().filter(|(_, p)| p.hand != Hand::Done).map(|(n, p)| (s.id.clone(), n, p.clone()))).collect()
    }
}

impl Links {
    /// Gives a torrent, a link list or a magnet to the engine for this link of the submission, which is written down already.
    pub(super) async fn give_list(&self, id: &str, part: usize, f: &Found, chosen: &[usize], dir: &Path, plan: &Plan, upload: bool) {
        let (metalink, bytes) = match &f.kind {
            Kind::Metalink(b) => (true, Some(b)),
            Kind::Torrent(b) => (false, Some(b)),
            Kind::Magnet => (false, None),
            _ => return,
        };
        let joining = match self.before_the_add(id, part, f, chosen, dir, plan).await {
            Ok(j) => j,
            Err(e) => {
                self.programs.book().refuse(id, part, &format!("Nothing was added: {e}"));
                let _ = self.programs.save();
                return;
            }
        };
        // It goes on with the new files, as it does for the owner (TORR-12), and all who have it follow.
        if let Some(gid) = joining.as_ref().and_then(|j| j.ended.as_deref())
            && let Ok(all) = self.everything().await
            && self.take_joined(id, part, &all, Some(gid)).await
        {
            return;
        }
        let later = self.programs.book().part(id, part).is_some_and(|(p, _)| p.later);
        let mut o = super::super::options(dir, plan.plain);
        merge_plan_options(&mut o, &plan.options, Vec::new(), false);
        o.insert("pause".into(), json!("true"));
        o.insert("pathweft-mark".into(), json!(mark(id, part)));
        if bytes.is_none() {
            // The owner's setting for magnets is for his own; a program says what it wants.
            o.insert("pause-metadata".into(), json!((plan.choose || later).to_string()));
        } else if plan.choose {
            // Its files are known already: it waits for the choice from the moment it is there, before its row is written down here (#766). Of a
            // link list each download waits (#794).
            o.insert("pathweft-choose".into(), json!("true"));
        }
        if metalink && !upload {
            o.insert("pathweft-no-torrents".into(), json!("true"));
        }
        if !chosen.is_empty() {
            o.insert("select-file".into(), json!(chosen.iter().map(usize::to_string).collect::<Vec<_>>().join(",")));
        }
        if let Some(places) = joining.as_ref().and_then(|j| j.places.as_ref()) {
            o.insert("pathweft-file-places".into(), json!(places));
        }
        let url = joining.map_or_else(|| f.url.clone(), |j| j.url);
        let mut again = true;
        let added = loop {
            let added = match bytes {
                Some(b) => self.rpc.add_file(metalink, base64::engine::general_purpose::STANDARD.encode(b), &o).await,
                None => self.rpc.add_uri(&[url.clone()], &o).await,
            };
            match added {
                // The download it was to join ended that moment: now it is a new one.
                Err(CallError::Rejected(e)) if e.contains("is just finished") && std::mem::take(&mut again) => tokio::time::sleep(Duration::from_millis(500)).await,
                added => break added,
            }
        };
        match added {
            Err(CallError::Rejected(e)) => {
                self.programs.book().refuse(id, part, &super::super::plain_error(&e));
                let _ = self.programs.save();
            }
            // Its rows tell what came of it, also when the answer was lost.
            Ok(gid) => self.let_in_as(id, part, false, Some(&gid)).await,
            Err(CallError::Uncertain(_)) => self.let_in(id, part, false).await,
        }
    }

    pub(super) async fn let_in(&self, id: &str, part: usize, last: bool) {
        self.let_in_as(id, part, last, None).await;
    }

    /// Writes the held downloads of a link down and lets them go. What does not work now is done in a later round. `answer`: the id that the
    /// engine gave.
    async fn let_in_as(&self, id: &str, part: usize, last: bool, answer: Option<&str>) {
        // What the engine holds only in its memory would be gone after a cut, while the submission says that it is there.
        if self.rpc.save_session().await.is_err() {
            return;
        }
        let Ok(all) = self.everything().await else { return };
        let mark = mark(id, part);
        let there = {
            let s = self.store();
            let rows = marked(&all, &mark, |gid| s.replaced.contains(gid));
            let mut b = self.programs.book();
            let asked = b.part(id, part).is_none_or(|(p, _)| p.hand == Hand::Asked);
            if asked && !rows.is_empty() && !b.take_over(id, part, &rows, last) {
                return;
            }
            (!asked || !rows.is_empty()).then_some(rows)
        };
        let rows = match there {
            Some(rows) => rows,
            None if self.take_joined(id, part, &all, answer).await => return,
            None if !self.programs.book().take_over(id, part, &[], last) => return,
            None => Vec::new(),
        };
        let done = self.programs.commit(|b| {
            b.shorten();
            b.number_files();
            true
        }).is_ok();
        if !done {
            return;
        }
        if !self.programs.book().part(id, part).is_some_and(|(p, _)| p.released) {
            if self.release(id, part, &rows).await.is_err() {
                return;
            }
            if let Some((p, _)) = self.programs.book().part(id, part) {
                p.released = true;
            }
        }
        // The engine writes first: a submission that says "done" over a session that still holds its files would leave them paused after a cut.
        if self.rpc.save_session().await.is_err() {
            return;
        }
        let hand = |to: Hand| if let Some((p, _)) = self.programs.book().part(id, part) { p.hand = to };
        hand(Hand::Done);
        if self.programs.save().is_err() {
            hand(Hand::Held);
        }
    }

    /// Lets the held downloads of a link go, first all of them to their places when they are to be next.
    async fn release(&self, id: &str, part: usize, rows: &[Held]) -> Result<(), String> {
        let first = self.programs.book().part(id, part).is_some_and(|(p, _)| p.first);
        for (at, r) in rows.iter().filter(|r| first && r.queued).enumerate() {
            self.rpc.change_position(&r.id, at as i64, "POS_SET").await.map_err(|e| e.to_string())?;
        }
        for r in rows.iter().filter(|r| r.waits) {
            if !self.stays_paused(id, part) {
                // Nobody starts it by hand here: one that waits for a choice is left.
                self.resume_or_leave(&r.id).await?;
            } else {
                self.hold_for_choice(&r.id).await?;
            }
        }
        Ok(())
    }

    /// It was added paused, waits for the choice of its files, or was paused while it was a job of TorBox.
    fn stays_paused(&self, id: &str, part: usize) -> bool {
        let mark = mark(id, part);
        let job = self.store().jobs.iter().any(|j| j.paused && j.asked.as_ref().is_some_and(|a| a.mark == mark));
        job || self.programs.book().part(id, part).is_none_or(|(p, _)| {
            // A paused exact magnet still needs its metadata. Its landing row is held
            // by the engine before any payload, and the automatic choice keeps it paused.
            (p.paused && !(p.names && p.later && p.torrent_select.is_some())) || p.choose && !p.names
        })
    }

    /// Links that a cut or a lost answer left half way.
    pub(super) async fn finish_lists(&self) {
        // While one is being added it is not half way.
        let Ok(_one) = self.programs.one.try_lock() else { return };
        self.claim_jobs();
        self.settle_choices().await;
        let open = self.programs.book().on_the_way();
        for (id, part, p) in open {
            // While its job is there, that decides (`start_here`).
            if self.has_job(&id, part) {
                continue;
            }
            self.let_in(&id, part, !p.here).await;
        }
        self.finish_joined().await;
        self.name_files().await;
        // What the engine does not take now it is told in the next round, and at the latest before everything is started.
        let _ = self.hold_lists().await;
    }
}

#[cfg(test)]
mod tests {
    use super::super::super::replacement::tests::{mock_rpc, test_links};
    use super::*;

    /// An engine with a list of three files, two of them in one torrent. It notes what it was asked.
    async fn engine(there: Arc<Mutex<bool>>, answers: bool) -> (crate::rpc_client::RpcClient, Arc<Mutex<Vec<String>>>) {
        engine_that_saves(there, answers, &[]).await
    }

    /// `saves`: which of the first times the session can be written; later ones all can.
    async fn engine_that_saves(there: Arc<Mutex<bool>>, answers: bool, saves: &[bool]) -> (crate::rpc_client::RpcClient, Arc<Mutex<Vec<String>>>) {
        let saves = Mutex::new(saves.iter().rev().copied().collect::<Vec<_>>());
        let said: Arc<Mutex<Vec<String>>> = Arc::default();
        let (noted, free) = (Arc::clone(&said), Mutex::new(HashSet::new()));
        let rpc = mock_rpc(move |method, params| {
            let ok = |v: Value| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": v });
            match method {
                "aria2.addMetalink" => {
                    noted.lock().unwrap().push(format!("add {} {}", params[2]["pause"].as_str().unwrap_or("-"), params[2]["pathweft-mark"].as_str().unwrap_or("-")));
                    *there.lock().unwrap() = true;
                    if answers { ok(json!(["plain", "helper", "torrent"])) } else { json!({}) }
                }
                "aria2.unpauseChosen" => {
                    let id = params[1].as_str().unwrap_or("").to_string();
                    noted.lock().unwrap().push(format!("go {id}"));
                    free.lock().unwrap().insert(id.clone());
                    ok(json!({ "gid": id, "left": false }))
                }
                "aria2.pause" => {
                    free.lock().unwrap().remove(params[1].as_str().unwrap_or(""));
                    ok(params[1].clone())
                }
                "aria2.changePosition" => {
                    noted.lock().unwrap().push(format!("place {} {}", params[1].as_str().unwrap_or(""), params[2]));
                    ok(params[2].clone())
                }
                "aria2.saveSession" if saves.lock().unwrap().pop() == Some(false) => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": "The disk is full" } }),
                "aria2.tellWaiting" if params[1] == 0 && *there.lock().unwrap() => {
                    let row = |id: &str, numbers: &str| json!({ "gid": id, "status": if free.lock().unwrap().contains(id) { "waiting" } else { "paused" }, "pathweftMark": format!("sub-x:0/{numbers}"), "files": [] });
                    let mut helper = row("helper", "2,3");
                    helper["belongsTo"] = json!("torrent");
                    ok(json!([row("plain", "1"), helper, row("torrent", "2,3")]))
                }
                "aria2.tellWaiting" | "aria2.tellActive" | "aria2.tellStopped" => ok(json!([])),
                _ => ok(json!("OK")),
            }
        }).await;
        (rpc, said)
    }

    /// A submission of files 1 and 3 of that list, about to be given to the engine.
    fn asked(l: &Links, here: bool) {
        let mut f = Found::default();
        f.kind = Kind::Metalink(b"list".to_vec());
        f.files = [1, 3].map(|n| LinkFile { index: n, path: format!("{n}.bin"), size: 4 }).into();
        let mut b = l.programs.book();
        let o = Order { program: "p1".into(), name: "Example".into(), key: "k".into(), fingerprint: "f".into(), folder: "D:/Out".into() };
        let id = b.begin(o, &[f]);
        let s = b.submissions.iter_mut().find(|s| s.id == id).unwrap();
        let one = s.items[0].clone();
        s.items = [1, 3].map(|n| Item { file: n, place: format!("D:\\Out\\{n}.bin"), ..one.clone() }).into();
        s.parts = vec![Part { hand: Hand::Asked, here, ..Default::default() }];
        s.id = "sub-x".into();
        b.adding = None;
    }

    fn ids(l: &Links) -> Vec<(String, State)> {
        l.programs.book().submissions[0].items.iter().map(|i| (i.id.clone(), i.state)).collect()
    }

    #[test]
    fn a_mark_belongs_to_one_link() {
        assert_eq!(numbers("sub-1:0/2,3", "sub-1:0"), Some(vec![2, 3]));
        assert_eq!(numbers("sub-1:0", "sub-1:0"), Some(vec![]));
        assert_eq!((numbers("sub-1:01", "sub-1:0"), numbers("sub-1:0/x", "sub-1:0"), numbers("sub-2:0", "sub-1:0")), (None, None, None));
    }

    #[tokio::test]
    async fn a_list_is_written_down_before_any_of_it_goes() {
        let (rpc, said) = engine(Arc::default(), true).await;
        let (l, dir) = test_links(rpc);
        asked(&l, true);
        let mut f = Found::default();
        f.kind = Kind::Metalink(b"list".to_vec());
        l.give_list("sub-x", 0, &f, &[1, 3], Path::new("D:/Out"), &Plan::default(), true).await;
        assert_eq!(*said.lock().unwrap(), ["add true sub-x:0", "go plain", "go torrent"]);
        assert_eq!(ids(&l), [("plain".into(), State::Open), ("torrent".into(), State::Open)]);
        assert_eq!(l.programs.book().submissions[0].parts[0].hand, Hand::Done);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn a_lost_answer_adds_nothing_twice() {
        let (rpc, said) = engine(Arc::default(), false).await;
        let (l, dir) = test_links(rpc);
        asked(&l, true);
        let mut f = Found::default();
        f.kind = Kind::Metalink(b"list".to_vec());
        l.give_list("sub-x", 0, &f, &[1, 3], Path::new("D:/Out"), &Plan::default(), true).await;
        l.finish_lists().await;
        assert_eq!(*said.lock().unwrap(), ["add true sub-x:0", "go plain", "go torrent"]);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn it_is_done_only_when_the_engine_has_written_it_down() {
        // The session is written before the files are let go, and not after.
        let (rpc, said) = engine_that_saves(Arc::default(), true, &[true, false]).await;
        let (l, dir) = test_links(rpc);
        asked(&l, true);
        l.programs.book().submissions[0].parts[0].first = true;
        let mut f = Found::default();
        f.kind = Kind::Metalink(b"list".to_vec());
        l.give_list("sub-x", 0, &f, &[1, 3], Path::new("D:/Out"), &Plan::default(), true).await;
        // All have their places before one of them can start.
        let went = ["add true sub-x:0", "place plain 0", "place torrent 1", "go plain", "go torrent"];
        assert_eq!(*said.lock().unwrap(), went);
        let hand = || l.programs.book().submissions[0].parts[0].hand;
        assert_eq!(hand(), Hand::Held);
        // A pause since then stays one.
        l.engine_does("aria2.pause", "plain").await.unwrap();
        l.finish_lists().await;
        assert_eq!((hand(), said.lock().unwrap().len()), (Hand::Done, went.len()));
        let _ = std::fs::remove_dir_all(&dir);

        // Paused by its program before it was let go at all.
        let (rpc, said) = engine(Arc::new(Mutex::new(true)), true).await;
        let (l, dir) = test_links(rpc);
        asked(&l, false);
        l.programs.book().paused("sub-x", 0);
        l.finish_lists().await;
        assert_eq!((said.lock().unwrap().len(), l.programs.book().submissions[0].parts[0].hand), (0, Hand::Done));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn after_a_cut_the_mark_decides() {
        // The engine has it: it is taken over and goes on, without another add.
        let (rpc, said) = engine(Arc::new(Mutex::new(true)), true).await;
        let (l, dir) = test_links(rpc);
        asked(&l, false);
        l.finish_lists().await;
        assert_eq!(*said.lock().unwrap(), ["go plain", "go torrent"]);
        assert_eq!(ids(&l), [("plain".into(), State::Open), ("torrent".into(), State::Open)]);
        let _ = std::fs::remove_dir_all(&dir);

        // It never came there: the files say so, and nothing is asked for again by itself.
        let (rpc, said) = engine(Arc::default(), true).await;
        let (l, dir) = test_links(rpc);
        asked(&l, false);
        l.finish_lists().await;
        assert!(said.lock().unwrap().is_empty() && ids(&l).iter().all(|(id, state)| id.is_empty() && *state == State::Failed));
        let _ = std::fs::remove_dir_all(&dir);

        // This run gave it and the answer is still out: it stays unknown.
        let (rpc, _) = engine(Arc::default(), true).await;
        let (l, dir) = test_links(rpc);
        asked(&l, true);
        l.finish_lists().await;
        assert!(ids(&l).iter().all(|(_, state)| *state == State::Uncertain));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn a_number_stands_for_the_file_that_was_shown() {
        let list = br#"<metalink xmlns="urn:ietf:params:xml:ns:metalink">
<file name="german.bin"><size>1</size><language>de</language><url>http://h.example/1</url></file>
<file name="english.bin"><size>2</size><language>en</language><url>http://h.example/2</url></file>
<file name="torrent.bin"><size>3</size><language>en</language><metaurl mediatype="torrent" name="torrent.bin">http://h.example/t.torrent</metaurl></file>
</metalink>"#;
        let english = HashMap::from([("metalink-language".to_string(), "en".to_string())]);
        let shown = [LinkFile { index: 1, path: "english.bin".into(), size: 2 }, LinkFile { index: 2, path: "torrent.bin".into(), size: 3 }];
        let check = |engine: &HashMap<String, String>, upload, chosen: &[usize]| check_list(list, engine, upload, &shown, chosen).map_err(|(why, _)| why);
        assert_eq!(check(&english, true, &[1, 2]), Ok(()));
        // Without that setting 1 would be the German file.
        assert_eq!(check(&HashMap::new(), true, &[1]), Err("not_added"));
        assert_eq!((check(&english, false, &[1]), check(&english, false, &[2]), check(&english, true, &[7])), (Ok(()), Err("needs_upload"), Err("not_in_list")));
    }

    #[test]
    fn marked_skips_belongs_to_helper_and_summary_selected_matches_full_files() {
        let helper = json!({ "gid": "1", "pathweftMark": "m", "belongsTo": "2" });
        let full_row = json!({
            "gid": "2",
            "pathweftMark": "m",
            "files": [
                { "index": "1", "path": "D:/Out/T/a.bin", "length": "100", "completedLength": "100", "selected": "true" },
                { "index": "2", "path": "D:/Out/T/b.bin", "length": "200", "completedLength": "0", "selected": "false" },
                { "index": "3", "path": "D:/Out/T/c.bin", "length": "300", "completedLength": "150", "selected": "true" }
            ]
        });
        let summary_row = json!({
            "gid": "2",
            "pathweftMark": "m",
            "pathweftFiles": {
                "count": 3,
                "selectedCount": 2,
                "first": { "index": "1", "path": "D:/Out/T/a.bin", "length": "100", "completedLength": "100", "uris": [] },
                "selected": [
                    { "index": "1", "path": "D:/Out/T/a.bin", "length": "100", "completedLength": "100" },
                    { "index": "3", "path": "D:/Out/T/c.bin", "length": "300", "completedLength": "150" }
                ]
            }
        });
        let rows = marked(&[helper, full_row.clone()], "m", |_| false);
        assert_eq!(rows.len(), 1);
        assert_eq!(rows[0].id, "2");

        let from_full = super::super::full::inside(&full_row);
        let from_summary = super::super::full::inside(&summary_row);
        assert_eq!(from_summary.len(), 2);
        assert_eq!((from_summary[0].index, from_summary[0].size, from_summary[0].done, from_summary[0].chosen),
                   (from_full[0].index, from_full[0].size, from_full[0].done, from_full[0].chosen));
        assert_eq!((from_summary[1].index, from_summary[1].size, from_summary[1].done, from_summary[1].chosen),
                   (from_full[2].index, from_full[2].size, from_full[2].done, from_full[2].chosen));

        // Held magnet / submitted torrent waiting for choice (summary has `first` only, no `selected`):
        // Items created with empty `path` (via `named`) get the exact same path, name, size and done as with full `files`.
        let held_full = json!({
            "gid": "3", "status": "paused", "dir": "D:/Out", "pathweftMark": "m", "totalLength": "600",
            "bittorrent": { "info": { "name": "Pack" } },
            "files": [
                { "index": "1", "path": "D:/Out/Pack/a.bin", "length": "100", "completedLength": "0", "selected": "true" },
                { "index": "2", "path": "D:/Out/Pack/sub/b.bin", "length": "200", "completedLength": "0", "selected": "true" },
                { "index": "3", "path": "D:/Out/Pack/c.bin", "length": "300", "completedLength": "0", "selected": "true" }
            ]
        });
        let held_summary = json!({
            "gid": "3", "status": "paused", "dir": "D:/Out", "pathweftMark": "m", "totalLength": "600",
            "bittorrent": { "info": { "name": "Pack" } },
            "pathweftFiles": {
                "count": 3, "selectedCount": 3,
                "first": { "index": "1", "path": "D:/Out/Pack/a.bin", "length": "100", "completedLength": "0", "uris": [] }
            }
        });
        let seen_full = super::super::from_engine(&held_full);
        let seen_sum = super::super::from_engine(&held_summary);
        let named_files = super::super::routes::named(&held_full);
        assert_eq!(named_files.len(), 3);
        let open_state = serde_json::to_value(super::super::State::Open).unwrap();
        for (index, name, size) in &named_files {
            let item: super::super::Item = serde_json::from_value(json!({
                "url": "magnet:?xt=urn:btih:0000000000000000000000000000000000000003",
                "name": name,
                "size": size,
                "file": index,
                "state": open_state,
                "part": 0
            }))
            .unwrap();
            let (of, df) = item.seen_as(&seen_full);
            let (os, ds) = item.seen_as(&seen_sum);
            assert_eq!(os.path, of.path);
            if *index == 2 {
                assert_eq!(os.path, r"D:\Out\Pack\sub\b.bin");
            }
            assert_eq!(os.name, of.name);
            assert_eq!(os.done, of.done);
            assert_eq!(ds, df);
            let eff_size_f = if of.size > 0 { of.size } else { item.size };
            let eff_size_s = if os.size > 0 { os.size } else { item.size };
            assert_eq!(eff_size_s, eff_size_f);
        }
    }
}
