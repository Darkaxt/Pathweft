//! DL-46 for a magnet that failed before its description came (#984). Its row stays in the engine's list until its time comes, and is added again
//! as by hand (replacement.rs): the torrent can be in the list by then, and both want their files. The times are not written down, as the engine
//! tries the failed ones of its list again at each start.

use super::replacement::Later;
use super::retry::{OUT_OF_REACH, addresses, wait};
use super::torrent_files::{SELECT, listed};
use super::{Job, Links, Plan, Step, minutes, now, plain_error};
use crate::resolver::{Found, Kind, magnet_hash};
use crate::rpc_client::CallError;
use serde_json::{Value, json};
use std::collections::{HashMap, HashSet};
use std::sync::{Mutex, MutexGuard};

#[derive(Debug, Clone, Copy, Default)]
struct Turn {
    /// Tries so far.
    times: u32,
    /// When it is tried again, 0 while it is not seen as failed.
    after: u64,
    /// Paused: only Resume starts it.
    held: bool,
}

impl Turn {
    fn due(&self) -> bool {
        !self.held && self.after > 0 && self.after <= now()
    }
}

/// The failed magnets that wait, by their ids.
#[derive(Default)]
pub(super) struct Magnets(Mutex<HashMap<String, Turn>>);

impl Magnets {
    fn all(&self) -> MutexGuard<'_, HashMap<String, Turn>> {
        self.0.lock().unwrap_or_else(|e| e.into_inner())
    }

    pub(super) fn due(&self) -> bool {
        self.all().values().any(Turn::due)
    }

    /// The failed rows were looked at: what is still due is none of them any more.
    pub(super) fn looked(&self) {
        self.all().retain(|_, t| !t.due());
    }

    pub(super) fn forget(&self, there: &HashSet<&str>) {
        self.all().retain(|gid, _| there.contains(gid.as_str()));
    }

    /// When it is tried again, 0 when that is not set.
    pub(super) fn next(&self, gid: &str) -> u64 {
        self.all().get(gid).filter(|t| !t.held).map_or(0, |t| t.after)
    }

    pub(super) fn held(&self, gid: &str) -> bool {
        self.all().get(gid).is_some_and(|t| t.held)
    }

    /// Pauses this one, or all of them; how many it were.
    pub(super) fn hold(&self, gid: Option<&str>) -> usize {
        let mut all = self.all();
        let waits = all.iter_mut().filter(|(g, t)| gid.is_none_or(|gid| gid == *g) && t.after > 0 && !t.held);
        waits.map(|(_, t)| t.held = true).count()
    }

    pub(super) fn words(&self, gid: &str, why: String) -> String {
        match self.next(gid).saturating_sub(now()) {
            0 => why,
            left => format!("{why}; again in {}", minutes(left)),
        }
    }
}

pub(super) fn is_magnet(address: &str) -> bool {
    address.get(..7).is_some_and(|start| start.eq_ignore_ascii_case("magnet:"))
}

/// A row of the engine that is a magnet without its description.
pub(super) fn is_unnamed(d: &Value) -> bool {
    addresses(d).first().is_some_and(|a| is_magnet(a))
}

impl Links {
    /// The caller has the reservation of this failed row. Gives nothing, as `due` says when it is looked at again: what fails here is tried again after the next wait.
    pub(super) async fn magnet_again(&self, gid: &str) {
        let times = {
            let mut all = self.magnets.all();
            let turn = all.entry(gid.to_string()).or_default();
            if turn.after == 0 {
                turn.after = now() + wait(turn.times);
            }
            if !turn.due() {
                return;
            }
            // For the case that it stays as it is.
            turn.times += 1;
            turn.after = now() + wait(turn.times);
            turn.times
        };
        if times > OUT_OF_REACH {
            self.magnets.all().remove(gid);
            return self.stays(gid);
        }
        let to = match self.add_again(gid).await {
            Ok(to) => Some(to),
            Err(e) => {
                tracing::info!("A magnet was not added again: {e}");
                // Of a lost answer `settle_moving` finds out.
                self.store().moving.get(gid).map(|m| m.to.clone())
            }
        };
        // The next wait of that one begins when it is seen as failed.
        if let Some(to) = to {
            self.magnets.all().insert(to, Turn { times, ..Default::default() });
        }
    }

    /// One that waits as a job, as an earlier version put it there: it becomes a download, or joins the one that has its torrent.
    pub(super) async fn hand_over_magnet(&self, job: &Job, url: &str) {
        let mut still = false;
        self.edit(&job.id, |j| if !j.paused { (j.step, still) = (Step::Adding, true) });
        if !still {
            return;
        }
        let added = self.add_magnet(job, url).await;
        let paused = self.store().jobs.iter().any(|j| j.id == job.id && j.paused);
        match added {
            Ok((gid, joined)) => {
                let change = |s: &mut super::Store| {
                    s.jobs.retain(|j| j.id != job.id);
                    Ok(())
                };
                if self.change_id(&mut self.store(), &job.id, &gid, change).is_err() {
                    // It is asked for again: nothing is added twice.
                    self.edit(&job.id, |j| {
                        j.not_added();
                        j.after = now() + 30;
                    });
                } else if paused && !joined {
                    let _ = self.engine_does("aria2.pause", &gid).await;
                }
                let _ = self.rpc.save_session().await;
            }
            Err(CallError::Rejected(e)) => self.edit(&job.id, |j| {
                j.not_added();
                j.fail(plain_error(&e));
            }),
            Err(CallError::Uncertain(_)) => self.edit(&job.id, |j| {
                j.not_added();
                j.after = now() + 30;
            }),
        }
        self.share_owned();
        let _ = self.save();
        self.admit_wake.notify_one();
    }

    async fn add_magnet(&self, job: &Job, url: &str) -> Result<(String, bool), CallError> {
        let mut f = Found::default();
        (f.kind, f.url) = (Kind::Magnet, url.into());
        let mut o = super::in_memory::whole(job.options.clone());
        o.insert("dir".into(), json!(job.dir));
        let files: Vec<usize> = listed(o.get(SELECT).and_then(Value::as_str).unwrap_or("")).into_iter().collect();
        let by_program = self.programs.has_download(&job.id) && !self.programs.is_shared(&job.id);
        if by_program && let Some(there) = self.held(&magnet_hash(&f).unwrap_or_default()).await.map_err(CallError::Uncertain)? {
            // As with a magnet that finds its torrent in the list: its files are chosen once they have names, each for its own place.
            let gid = there["gid"].as_str().unwrap_or_default().to_string();
            self.programs.choose_later(&job.id, &gid, &Later { dir: job.dir.clone(), files, own: String::new() }, true);
            return Ok((gid, true));
        }
        let plan = Plan { dir: Some(job.dir.clone()), start: job.start.clone(), by_program, choose: o.get("pause-metadata").is_some_and(|p| p == "true"), ..Default::default() };
        let added = self.add_torrent(&f, o, &files, &plan).await?;
        if added.joined && !by_program {
            self.programs.share(&added.gid);
        }
        Ok((added.gid, added.joined))
    }
}
