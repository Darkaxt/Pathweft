//! From a job to a download of the engine (#470, #476, #482). The download's id is chosen and saved before the engine is asked to add it, and
//! the job stays in the list until the engine has it, has it paused or not as the user last wanted, and has saved it.

use super::engine::{Flight, NOT_THE_FILE, done};
use super::mirrors::{folder_and_name, site_name};
use super::replacement::{Next, OUTPUT, job_for, not_there};
use super::{Handed, Job, Links, Source, Step, Store, Work, key_of, now, path_key};
use crate::rpc_client::CallError;
use crate::resolver::text::same_size;
use aria2_core::filesystem::control_file::ControlFile;
use aria2_core::request::request_group::GroupId;
use serde_json::{Value, json};
use std::collections::HashSet;
use std::path::Path;
use std::sync::Arc;
use std::time::{Duration, Instant};

/// So often what fails is tried again once a second, then every 5 seconds.
const TRIES: u32 = 10;
const CANNOT_SAVE: &str = "The list of downloads cannot be saved; trying again";

impl Job {
    /// The engine does not have it.
    pub(super) fn not_added(&mut self) {
        self.step = Step::Waiting;
        self.gid.clear();
    }

    /// The download it becomes. `now` is the job as it is in the list: mirrors may have come to it while it was handed over (DL-38).
    pub(super) fn as_download(&self, source: &Source, now: &Self) -> Handed {
        // Another mirror has its own fresh link still to come.
        let fresh = self.again && !self.turned;
        let mut mirrors = now.mirrors.clone();
        mirrors.gave_a_link();
        let place = mirrors.place();
        let words = [if matches!(source, Source::TorBox { .. }) { "Through TorBox" } else { &place }, if !fresh { "" } else if matches!(source, Source::Direct { .. }) { "Tried again" } else { "Fresh link" }];
        let note = words.into_iter().filter(|w| !w.is_empty()).collect::<Vec<_>>().join(", ");
        let (size, size_precision) = now.known_size(source).unwrap_or((0, None));
        let empty = size == 0 && now.known_size(source).is_some();
        let key = if self.unnamed { String::new() } else { path_key(&self.dir, &self.name) };
        Handed { source: source.clone(), note, refreshed: fresh && self.busy == 0, had: self.had, busy: self.busy, silent: self.silent, renewing: false, restart_416_used: self.restart_416_used, single_use: self.single_use, mirrors, key, size, size_precision, damage: self.damage.clone(), account_user: self.account_user.clone(), empty, at: super::now(), password: self.password.clone() }
    }
}

impl Store {
    /// The rows of the engine that still are jobs: nobody else shows, counts or changes them.
    pub(super) fn adding(&self) -> impl Iterator<Item = &String> {
        self.jobs.iter().filter(|j| j.step == Step::Adding && !j.gid.is_empty()).map(|j| &j.gid)
    }
}

impl Links {
    /// DL-38: another file may have got a job's name since it came to the list, or its size was not known then (#598). One that has written
    /// something itself keeps its name.
    pub(super) async fn name_now(&self, job: &mut Job, source: &Source) {
        let Some(size) = job.known_size(source) else { return };
        if job.unnamed || job.had > 0 || job.options.contains_key(OUTPUT) || !job.dir.join(&job.name).exists() {
            return;
        }
        let there = self.everything().await.unwrap_or_default();
        let mut taken = self.store().jobs.iter().filter(|j| j.id != job.id).map(|j| path_key(&j.dir, &j.name)).collect();
        loop {
            let name = self.store().own_name(&there, &mut taken, &job.dir, &job.name, Some(size));
            let begun = ControlFile::load(&ControlFile::control_path_for(&job.dir.join(&name))).await.ok().flatten().map_or(0, |c| c.total_length());
            if begun == 0 || same_size((begun, None), size) {
                job.name = name;
                return;
            }
        }
    }

    /// What the engine has of a download, None when it does not have it. One it does not know may still be on its way for `late`; an answer
    /// that does not come is asked for again.
    pub(super) async fn there(&self, gid: &str, late: Duration) -> Option<Value> {
        let since = Instant::now();
        loop {
            match self.rpc.call_checked("aria2.tellStatus", vec![json!(gid)]).await {
                Ok(d) => return Some(d),
                Err(CallError::Rejected(e)) if not_there(&e) && since.elapsed() >= late => return None,
                Err(_) => tokio::time::sleep(Duration::from_secs(1)).await,
            }
        }
    }

    /// The engine took it, `paused` or not (None: not known). It stays a job until the engine is seen to have it as the user last asked for,
    /// and both that and an end it came to meanwhile are saved. Nothing here is given up: what fails is tried again, and the row says so.
    pub(super) async fn settle(&self, job: &Job, gid: &str, mut paused: Option<bool>, starts: bool) {
        let Work::File { source } = &job.work else { return };
        let mut tries = 0;
        loop {
            if tries > 0 {
                tokio::time::sleep(Duration::from_secs(if tries > TRIES { 5 } else { 1 })).await;
            }
            let Some(wanted) = self.store().jobs.iter().find(|j| j.id == job.id).map(|j| j.paused) else { return };
            if paused != Some(wanted) {
                paused = match self.rpc.call_checked(if wanted { "aria2.pause" } else { "aria2.unpauseChosen" }, vec![json!(gid)]).await {
                    Ok(_) => Some(wanted),
                    // It is so already, it has ended, or the change before this one is still under way.
                    Err(CallError::Rejected(_)) => match self.there(gid, Duration::ZERO).await.as_ref().and_then(|d| d["status"].as_str()) {
                        Some("paused") => Some(true),
                        Some("active" | "waiting") => Some(false),
                        _ => Some(wanted),
                    },
                    // It may have happened or not (#482).
                    Err(CallError::Uncertain(_)) => None,
                };
                tries = if paused == Some(wanted) { 0 } else { tries + 1 };
                continue;
            }
            if let Err(e) = self.rpc.save_session().await {
                if tries == 0 {
                    tracing::warn!("The engine's list is not saved with a new download: {e}");
                }
                self.edit(&job.id, |j| j.note = CANNOT_SAVE.into());
                tries += 1;
                continue;
            }
            // Only now: what ends after the save is in the saved list, what ended before it is not (#485).
            let Some(d) = self.there(gid, Duration::ZERO).await else {
                self.edit(&job.id, |j| {
                    j.not_added();
                    j.fail("The engine no longer has it");
                });
                self.share_owned();
                return;
            };
            let over = match d["status"].as_str() {
                Some("paused") if !wanted => { paused = None; false }
                Some("active" | "waiting") if wanted => { paused = None; false }
                Some("complete") if self.is_a_page(job, source, &d) => self.job_again(job, source, gid, &d, true).await,
                Some("complete") => {
                    // Its finish first, then a saved list without it: the one before may still have it running (#485).
                    let kept = self.keep_finish(&d) && self.rpc.save_session().await.is_ok();
                    if !kept {
                        self.edit(&job.id, |j| j.note = CANNOT_SAVE.into());
                    }
                    kept && self.handed(job, gid, wanted, starts)
                }
                // Paused by the user as it failed: only he starts it again.
                Some("error") if wanted => self.job_again(job, source, gid, &d, false).await,
                _ => self.handed(job, gid, wanted, starts),
            };
            if over {
                return;
            }
            tries += 1;
        }
    }

    fn is_a_page(&self, job: &Job, source: &Source, d: &Value) -> bool {
        self.store().jobs.iter().find(|j| j.id == job.id).is_some_and(|j| job.as_download(source, j).not_the_file(done(d)))
    }

    /// It ended before it was handed over: the job goes on at once, with its next address or, `page` false, when the user resumes it. False,
    /// with nothing changed, when that could not be read or written down.
    pub(super) async fn job_again(&self, job: &Job, source: &Source, gid: &str, d: &Value, page: bool) -> bool {
        let Ok(options) = self.kept_options(gid, d).await else { return false };
        let (dir, name) = folder_and_name(d).unwrap_or_else(|| (job.dir.clone(), job.name.clone()));
        let before = page.then(|| options.clone());
        let failed = {
            let mut s = self.store();
            let Some(at) = s.jobs.iter().position(|j| j.id == job.id) else { return true };
            let mut h = job.as_download(source, &s.jobs[at]);
            let next = if page {
                h.mirrors.ended(format!("{}: {NOT_THE_FILE}", site_name(source)));
                Next::BadPage(h.mirrors.next(now()))
            } else {
                Next::Restart
            };
            let mut new = job_for(job.id.clone(), h, if page { 0 } else { done(d) }, &dir, &name, options, next);
            (new.paused, new.unnamed) = (s.jobs[at].paused, name.is_empty());
            let failed = new.step == Step::Failed;
            let old = std::mem::replace(&mut s.jobs[at], new);
            s.replaced.insert(gid.into());
            if let Err(e) = self.write(&mut s) {
                tracing::warn!("{e}");
                s.jobs[at] = old;
                s.jobs[at].note = CANNOT_SAVE.into();
                s.replaced.remove(gid);
                return false;
            }
            if let Some(before) = &before {
                self.clear_page(&mut s, &job.id, &dir.join(&name), d, before);
            }
            failed
        };
        if failed {
            self.signal_failure();
        }
        self.share_owned();
        self.drop_result(gid).await;
        self.wake_all();
        true
    }

    /// The job is a download of the engine from now on, once that is written down (#476). False, with nothing changed, when it could not be
    /// or the user meanwhile wants it otherwise than the engine has it. The start of a decision by speed is given only without a pause.
    pub(super) fn handed(&self, job: &Job, gid: &str, paused: bool, starts: bool) -> bool {
        let Work::File { source } = &job.work else { return true };
        {
            let mut s = self.store();
            let at = s.jobs.iter().position(|j| j.id == job.id);
            if at.is_some_and(|i| s.jobs[i].paused != paused) {
                return false;
            }
            let h = job.as_download(source, at.map_or(job, |i| &s.jobs[i]));
            let change = |s: &mut Store| {
                s.jobs.retain(|j| j.id != job.id);
                s.downloads.insert(gid.into(), h);
                Ok(())
            };
            if self.change_id(&mut s, &job.id, gid, change).is_err() {
                if let Some(i) = at {
                    s.jobs[i].note = CANNOT_SAVE.into();
                }
                return false;
            }
            if let Some(gid) = GroupId::from_hex_string(gid).filter(|_| starts && !paused) {
                self.permits.grant(gid);
            }
        }
        self.share_owned();
        true
    }

    /// The engine's rows of these jobs, also of one that was handed over meanwhile: each counts once, as its job.
    pub(super) fn rows_of<'a>(&self, jobs: impl Iterator<Item = &'a String>) -> HashSet<String> {
        let s = self.store();
        jobs.filter_map(|id| match s.jobs.iter().find(|j| j.id == *id) {
            Some(j) => (!j.gid.is_empty()).then(|| j.gid.clone()),
            None => s.moved.get(id).map(|(gid, _)| gid.clone()),
        })
        .collect()
    }

    /// Hand-overs the last run did not finish, each on its own: one that cannot be looked up holds up nothing else (#488). Until it is
    /// settled its row counts as its job's, so it gets no start.
    pub(super) fn after_restart(self: &Arc<Self>) -> Vec<tokio::task::JoinHandle<()>> {
        let open: Vec<Job> = self.store().jobs.iter().filter(|j| j.step == Step::Adding).cloned().collect();
        let one = |j: Job| {
            let (links, flight) = (Arc::clone(self), Flight::of(self, &j.id));
            tokio::spawn(async move {
                let _flight = flight;
                links.recover(j).await;
                links.share_owned();
                let _ = links.save();
            })
        };
        open.into_iter().map(one).collect()
    }

    async fn recover(&self, j: Job) {
        let mut gid = Some(j.gid.clone()).filter(|g| !g.is_empty());
        // An earlier version did not note the id.
        while gid.is_none() {
            match self.find_download(&j.dir, &j.name).await {
                Ok(None) => return self.edit(&j.id, Job::not_added),
                Ok(found) => gid = found,
                Err(_) => tokio::time::sleep(Duration::from_secs(1)).await,
            }
        }
        let gid = gid.unwrap_or_default();
        if let Some(d) = self.there(&gid, Duration::ZERO).await {
            self.edit(&j.id, |j| j.gid.clone_from(&gid));
            self.share_owned();
            return self.settle(&j, &gid, Some(d["status"] == "paused"), false).await;
        }
        // It finished, and only the end of its job was not written down any more (#485), or it never came to the engine. A history that
        // cannot be read says neither (#486).
        loop {
            match self.finished.has(&gid) {
                Ok(true) => {
                    let change = |s: &mut Store| {
                        s.jobs.retain(|k| k.id != j.id);
                        Ok(())
                    };
                    if self.change_id(&mut self.store(), &j.id, &gid, change).is_ok() {
                        return;
                    }
                }
                Ok(false) => return self.edit(&j.id, Job::not_added),
                Err(e) => tracing::warn!("Finish history: {e}"),
            }
            tokio::time::sleep(Duration::from_secs(5)).await;
        }
    }

    async fn find_download(&self, dir: &Path, name: &str) -> Result<Option<String>, String> {
        let wanted = path_key(dir, name);
        Ok(self.everything().await?.iter().find(|d| crate::rpc_client::first_file(d)["path"].as_str().is_some_and(|p| key_of(p) == wanted)).and_then(|d| d["gid"].as_str().map(str::to_string)))
    }
}
