//! From a job to a download of the engine (#470, #476, #482). The download's id is chosen and saved before the engine is asked to add it, and
//! the job stays in the list until the engine has it, has it paused or not as the user last wanted, and has saved it.

use super::replacement::not_there;
use super::{Handed, Job, Links, Source, Step, Store, Work, key_of, now, path_key};
use crate::rpc_client::CallError;
use aria2_core::request::request_group::GroupId;
use serde_json::json;
use std::collections::HashSet;
use std::path::Path;
use std::time::{Duration, Instant};

/// So often a refusal, or a list that cannot be saved, is tried again: once a second.
const TRIES: u32 = 10;

impl Job {
    /// The engine does not have it.
    pub(super) fn not_added(&mut self) {
        self.step = Step::Waiting;
        self.gid.clear();
    }
}

impl Store {
    /// The rows of the engine that still are jobs: nobody else shows, counts or changes them.
    pub(super) fn adding(&self) -> impl Iterator<Item = &String> {
        self.jobs.iter().filter(|j| j.step == Step::Adding && !j.gid.is_empty()).map(|j| &j.gid)
    }
}

impl Links {
    /// The engine's word for a download, None when it does not have it. One it does not know may still be on its way for `late`; an answer
    /// that does not come is asked for again.
    pub(super) async fn there(&self, gid: &str, late: Duration) -> Option<String> {
        let since = Instant::now();
        loop {
            match self.rpc.call_checked("aria2.tellStatus", vec![json!(gid)]).await {
                Ok(d) => return Some(d["status"].as_str().unwrap_or("").into()),
                Err(CallError::Rejected(e)) if not_there(&e) && since.elapsed() >= late => return None,
                Err(_) => tokio::time::sleep(Duration::from_secs(1)).await,
            }
        }
    }

    /// The engine has it, paused or not. It becomes a download once that is what the user last asked for and the engine has saved its list.
    pub(super) async fn settle(&self, job: &Job, gid: &str, mut paused: bool, starts: bool) {
        let mut tries = 0;
        loop {
            let Some(wanted) = self.store().jobs.iter().find(|j| j.id == job.id).map(|j| j.paused) else { return };
            if wanted != paused {
                match self.rpc.call_checked(if wanted { "aria2.pause" } else { "aria2.unpause" }, vec![json!(gid)]).await {
                    Ok(_) => (paused, tries) = (wanted, 0),
                    Err(CallError::Rejected(e)) => {
                        // It is so already, or it has ended; else the change before this one is still under way.
                        let so = match self.there(gid, Duration::ZERO).await.as_deref() {
                            Some("paused") => wanted,
                            Some("active" | "waiting") => !wanted,
                            _ => true,
                        };
                        if so || tries >= TRIES {
                            if !so {
                                tracing::warn!("The engine refuses a change of a new download: {e}");
                            }
                            (paused, tries) = (wanted, 0);
                        } else {
                            tries += 1;
                            tokio::time::sleep(Duration::from_secs(1)).await;
                        }
                    }
                    Err(CallError::Uncertain(_)) => tokio::time::sleep(Duration::from_secs(1)).await,
                }
                continue;
            }
            if let Err(e) = self.rpc.save_session().await {
                if tries < TRIES {
                    tries += 1;
                    tokio::time::sleep(Duration::from_secs(1)).await;
                    continue;
                }
                tracing::warn!("The engine's list is not saved with a new download: {e}");
            }
            if self.handed(job, gid, paused, starts) {
                return;
            }
        }
    }

    /// The job is a download of the engine from now on. False, with nothing changed, when the user meanwhile wants it otherwise than the
    /// engine has it. The start of a decision by speed is given only without a pause.
    pub(super) fn handed(&self, job: &Job, gid: &str, paused: bool, starts: bool) -> bool {
        let Work::File { source } = &job.work else { return true };
        // Another mirror has its own fresh link still to come.
        let fresh = job.again && !job.turned;
        {
            let mut s = self.store();
            // Mirrors may have come to it while it was handed over (DL-38).
            let mut mirrors = job.mirrors.clone();
            if let Some(j) = s.jobs.iter().find(|j| j.id == job.id) {
                if j.paused != paused {
                    return false;
                }
                mirrors = j.mirrors.clone();
            }
            mirrors.gave_a_link();
            let place = mirrors.place();
            let words = [if matches!(source, Source::TorBox { .. }) { "Through TorBox" } else { &place }, if !fresh { "" } else if matches!(source, Source::Direct { .. }) { "Tried again" } else { "Fresh link" }];
            let note = words.into_iter().filter(|w| !w.is_empty()).collect::<Vec<_>>().join(", ");
            let key = if job.unnamed { String::new() } else { path_key(&job.dir, &job.name) };
            s.jobs.retain(|j| j.id != job.id);
            s.downloads.insert(gid.into(), Handed { source: source.clone(), note, refreshed: fresh && job.busy == 0, had: job.had, busy: job.busy, silent: job.silent, renewing: false, restart_416_used: job.restart_416_used, single_use: job.single_use, mirrors, key, size: job.size, size_precision: job.size_precision, at: now(), password: job.password.clone() });
            s.note_moved(&job.id, gid);
            self.programs.moved(&job.id, gid);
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

    /// Hand-overs the last run did not finish.
    pub(super) async fn after_restart(&self) {
        let open: Vec<Job> = self.store().jobs.iter().filter(|j| j.step == Step::Adding).cloned().collect();
        for j in open {
            // An earlier version did not note the id.
            let gid = if j.gid.is_empty() { self.find_download(&j.dir, &j.name).await.ok().flatten() } else { Some(j.gid.clone()) };
            let row = match gid {
                Some(gid) => self.there(&gid, Duration::ZERO).await.map(|status| (gid, status == "paused")),
                None => None,
            };
            match row {
                Some((gid, paused)) => {
                    self.edit(&j.id, |j| j.gid.clone_from(&gid));
                    self.share_owned();
                    self.settle(&j, &gid, paused, false).await;
                }
                None => self.edit(&j.id, Job::not_added),
            }
            let _ = self.save();
        }
    }

    async fn find_download(&self, dir: &Path, name: &str) -> Result<Option<String>, String> {
        let wanted = path_key(dir, name);
        Ok(self.everything().await?.iter().find(|d| d["files"][0]["path"].as_str().is_some_and(|p| key_of(p) == wanted)).and_then(|d| d["gid"].as_str().map(str::to_string)))
    }
}
