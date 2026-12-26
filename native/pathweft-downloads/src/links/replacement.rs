//! A stopped engine row has one replacement owner until the queue is durable.

use super::{Handed, Job, Links, Store};
use serde_json::{Map, Value, json};
use std::path::Path;

#[derive(Clone, Copy)]
pub(super) enum Next {
    Refresh,
    RestartFromZero,
    Restart,
    Mirror(usize),
    /// A successful engine result that is a page instead of the promised file.
    BadPage(Option<usize>),
}

pub(super) struct Replacement<'a> {
    links: &'a Links,
    gid: &'a str,
}

impl Drop for Replacement<'_> {
    fn drop(&mut self) {
        self.links.again.lock().unwrap_or_else(|e| e.into_inner()).remove(self.gid);
    }
}

impl Links {
    pub(super) fn reserve_replacement<'a>(&'a self, gid: &'a str) -> Option<Replacement<'a>> {
        if !self.again.lock().unwrap_or_else(|e| e.into_inner()).insert(gid.to_string()) {
            return None;
        }
        Some(Replacement { links: self, gid })
    }

    /// Queue the replacement before changing program IDs or removing the old engine result.
    pub(super) async fn back_to_waiting(&self, gid: &str, had: u64, dir: &Path, name: &str, options: Map<String, Value>, next: Next) -> Result<String, String> {
        let id = super::new_id();
        let retain = matches!(next, Next::BadPage(_));
        self.store().replace_handed(gid, retain, |h| job_for(id.clone(), h, had, dir, name, options, next),
            |s| crate::modules::write_json_atomic(&self.dir.join("links.json"), s))?;
        self.programs.moved(gid, &id);
        if matches!(next, Next::BadPage(None)) {
            self.signal_failure();
        }
        let _ = self.rpc.remove_download_result(gid).await;
        self.share_owned();
        let _ = self.rpc.save_session().await;
        self.wake.notify_one();
        Ok(id)
    }
}

pub(super) fn job_for(id: String, mut h: Handed, had: u64, dir: &Path, name: &str, mut options: Map<String, Value>, next: Next) -> Job {
    if matches!(next, Next::RestartFromZero) {
        h.restart_416_used = true;
    } else if matches!(next, Next::Restart | Next::Mirror(_) | Next::BadPage(Some(_))) {
        h.restart_416_used = false;
    }
    let mirror = match next {
        Next::Restart if h.mirrors.several() => {
            h.mirrors.restart();
            Some(0)
        }
        Next::Mirror(to) => Some(to),
        Next::BadPage(to) => {
            // The engine reports a path, not a file identity. Do not delete or resume
            // anything at that path: the disk entry may already be someone else's file.
            for (key, value) in [("continue", "false"), ("allow-overwrite", "false"), ("auto-file-renaming", "true")] {
                options.insert(key.into(), json!(value));
            }
            to
        }
        _ => None,
    };
    let reason = matches!(next, Next::BadPage(None)).then(|| h.mirrors.words());
    let mut job = Job::replacement(id, h, had, dir, name, options, mirror);
    if let Some(reason) = reason {
        job.fail(reason);
    }
    job
}

impl Store {
    pub(super) fn replace_handed(&mut self, gid: &str, retain: bool, make: impl FnOnce(Handed) -> Job, save: impl FnOnce(&Self) -> Result<(), String>) -> Result<(), String> {
        let old = self.downloads.remove(gid).ok_or("This download is no longer waiting for a replacement")?;
        self.jobs.push(make(old.clone()));
        if retain {
            let mut rejected = old.clone();
            rejected.rejected_page = true;
            self.downloads.insert(gid.to_string(), rejected);
        }
        if let Err(e) = save(self) {
            self.jobs.pop();
            self.downloads.insert(gid.to_string(), old);
            return Err(e);
        }
        Ok(())
    }
}
