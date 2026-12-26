//! A stopped engine row has one replacement owner until the queue is durable.

use super::mirrors::folder_and_name;
use super::engine::done;
use super::{Handed, Job, Links, Moving, Store, now, plain_error};
use crate::rpc_client::{CallError, RpcClient};
use serde_json::{Map, Value, json};
use std::path::Path;
use std::sync::{Arc, OnceLock, Weak};

#[derive(Clone, Copy)]
pub(super) enum Next {
    Refresh,
    RestartFromZero,
    Restart,
    Mirror(usize),
    /// The same address after so many seconds; the row's note says why (DL-46).
    Later(u64),
    /// A successful engine result that is a page instead of the promised file.
    BadPage(Option<usize>, bool),
}

/// The one owner of every download that is added again, for the parts of the service beside it.
static LINKS: OnceLock<Weak<Links>> = OnceLock::new();

/// Byparr's or a site sign-in's new try in place of a failed row. Refused while something else replaces the row.
pub(crate) async fn add_instead(rpc: &RpcClient, gid: &str, uris: &[String], options: &Map<String, Value>) -> Result<String, CallError> {
    let Some(links) = LINKS.get().and_then(Weak::upgrade) else { return rpc.add_uri(uris, options).await };
    let Some(_reservation) = links.reserve_replacement(gid) else {
        return Err(CallError::Rejected("This download is being added again already".into()));
    };
    links.move_in_engine(gid, uris, options).await
}

/// How long a list read before a change may still be on its way.
const RECENT: u64 = 60;
/// An add whose answer was lost may still arrive so long after.
const LATE: u64 = 30;

/// An id for the engine. Its own start with the clock, far above these, so the two never meet.
fn engine_id() -> String {
    const FROM: u64 = 1 << 40;
    format!("{:016x}", FROM + rand::random::<u64>() % ((1 << 50) - FROM))
}

/// The engine's words for an id it does not have; any other refusal says nothing about the row.
fn not_there(refusal: &str) -> bool {
    refusal.contains("is not found") || refusal.contains("No such download")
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
        let mine = Replacement { links: self, gid };
        let s = self.store();
        (!s.replaced.contains(gid) && !s.moving.contains_key(gid)).then_some(mine)
    }

    /// From now on `add_instead` goes through this list.
    pub fn serve_modules(self: &Arc<Self>) {
        let _ = LINKS.set(Arc::downgrade(self));
    }

    fn write(&self, s: &Store) -> Result<(), String> {
        crate::modules::write_json_atomic(&self.dir.join("links.json"), s)
    }

    /// Adds a failed row again under an id that is written down first. The caller holds its reservation.
    pub(super) async fn move_in_engine(&self, gid: &str, uris: &[String], options: &Map<String, Value>) -> Result<String, CallError> {
        let to = engine_id();
        let mut options = options.clone();
        options.insert("gid".into(), json!(to));
        {
            let mut s = self.store();
            s.moving.insert(gid.into(), Moving { to: to.clone(), since: now() });
            if let Err(e) = self.write(&s) {
                s.moving.remove(gid);
                return Err(CallError::Rejected(e));
            }
        }
        self.share_owned();
        match self.rpc.add_uri(uris, &options).await {
            Ok(_) => {}
            Err(CallError::Rejected(e)) => {
                self.not_moved(gid);
                return Err(CallError::Rejected(e));
            }
            // It may have arrived, or still arrive: `settle_moving` finds out.
            Err(e) => if self.rpc.call_checked("aria2.tellStatus", vec![json!(to)]).await.is_err() { return Err(e) },
        }
        self.finish_move(gid, &to).await;
        Ok(to)
    }

    async fn finish_move(&self, gid: &str, to: &str) {
        // The engine's own list first: after a crash in between the new row is found by its id.
        let _ = self.rpc.save_session().await;
        {
            let mut s = self.store();
            if !s.commit_move(gid, to) {
                return;
            }
            self.programs.moved(gid, to);
            if let Err(e) = self.write(&s) {
                tracing::warn!("{e}");
            }
        }
        self.share_owned();
        self.drop_result(gid).await;
    }

    fn not_moved(&self, gid: &str) {
        {
            let mut s = self.store();
            s.moving.remove(gid);
            if let Some(h) = s.downloads.get_mut(gid) {
                h.renewing = false;
            }
        }
        self.share_owned();
        let _ = self.save();
    }

    /// Adds whose answer was lost, also in the last run: the engine knows by the chosen id whether they arrived.
    async fn settle_moving(&self) {
        let open: Vec<(String, Moving)> = self.store().moving.iter().map(|(g, m)| (g.clone(), m.clone())).collect();
        for (gid, m) in open {
            if self.again.lock().unwrap_or_else(|e| e.into_inner()).contains(&gid) {
                continue;
            }
            match self.rpc.call_checked("aria2.tellStatus", vec![json!(m.to)]).await {
                Ok(_) => self.finish_move(&gid, &m.to).await,
                Err(CallError::Rejected(e)) if not_there(&e) && now().saturating_sub(m.since) > LATE => self.not_moved(&gid),
                Err(_) => {}
            }
        }
    }

    /// Takes the engine's row of a replaced download away. Until that is certain the row counts for nothing: it is not shown, not
    /// tried again and no finished download.
    pub(super) async fn drop_result(&self, gid: &str) {
        let gone = self.rpc.remove_download_result(gid).await.is_ok()
            || matches!(self.rpc.call_checked("aria2.tellStatus", vec![json!(gid)]).await, Err(CallError::Rejected(e)) if not_there(&e));
        if gone && self.store().replaced.remove(gid) {
            self.share_owned();
            let _ = self.save();
        }
    }

    /// The rows that could not be taken away when they were replaced.
    pub(super) async fn drop_replaced(&self) {
        self.settle_moving().await;
        let left: Vec<String> = self.store().replaced.iter().cloned().collect();
        for gid in left {
            // One that is being replaced this moment is taken away there.
            if !self.again.lock().unwrap_or_else(|e| e.into_inner()).contains(&gid) {
                self.drop_result(&gid).await;
            }
        }
    }

    /// Queue the replacement before removing the old engine result. `next` sees the row as it is at that moment: a mirror may have
    /// come to it since the caller looked.
    pub(super) async fn back_to_waiting(&self, gid: &str, had: u64, dir: &Path, name: &str, options: Map<String, Value>, next: impl FnOnce(&mut Handed) -> Next + Send) -> Result<String, String> {
        let id = super::new_id();
        let mut failed = false;
        {
            let mut s = self.store();
            let make = |mut h: Handed| {
                let next = next(&mut h);
                failed = matches!(next, Next::BadPage(None, _));
                job_for(id.clone(), h, had, dir, name, options, next)
            };
            s.replace_handed(gid, make, |s| self.write(s))?;
            s.note_moved(gid, &id);
            self.programs.moved(gid, &id);
        }
        if failed {
            self.signal_failure();
        }
        self.share_owned();
        self.drop_result(gid).await;
        let _ = self.rpc.save_session().await;
        self.wake.notify_one();
        Ok(id)
    }

    /// DL-26: adds a failed download once more, or puts it back among the waiting ones.
    pub(super) async fn add_again(&self, gid: &str) -> Result<String, String> {
        let status = self.rpc.tell_status(gid).await?;
        if status["status"] != "error" {
            return Err("Only a failed download can be tried again".into());
        }
        let mut o = self.kept_options(gid).await?;

        // A download that came from a resolver or TorBox asks its source for a fresh link even
        // when its one automatic DL-16 try was already used.
        if self.store().downloads.contains_key(gid) {
            let (dir, name) = folder_and_name(&status).ok_or("The download's file path is unknown")?;
            return self.back_to_waiting(gid, done(&status), &dir, &name, o, |_| Next::Restart).await;
        }

        let uris: Vec<String> = if let Some(info_hash) = status.get("infoHash").and_then(Value::as_str).filter(|s| !s.is_empty()) {
            let mut magnet = format!("magnet:?xt=urn:btih:{info_hash}");
            if let Some(name) = status["bittorrent"]["info"]["name"].as_str().filter(|s| !s.is_empty()) {
                let encoded = url::form_urlencoded::byte_serialize(name.as_bytes()).collect::<String>();
                magnet.push_str(&format!("&dn={encoded}"));
            }
            if let Some(tiers) = status["bittorrent"]["announceList"].as_array() {
                for tier in tiers {
                    for tr in tier.as_array().into_iter().flatten().filter_map(Value::as_str) {
                        if !tr.is_empty() {
                            let encoded = url::form_urlencoded::byte_serialize(tr.as_bytes()).collect::<String>();
                            magnet.push_str(&format!("&tr={encoded}"));
                        }
                    }
                }
            }
            // Preserve file selection from status if not already in options.
            if !o.contains_key("select-file") {
                if let Some(files) = status["files"].as_array() {
                    let selected: Vec<String> = files
                        .iter()
                        .filter(|f| f["selected"] == "true")
                        .filter_map(|f| f["index"].as_str().map(str::to_string))
                        .collect();
                    if !selected.is_empty() && selected.len() < files.len() {
                        o.insert("select-file".into(), json!(selected.join(",")));
                    }
                }
            }
            vec![magnet]
        } else {
            let list: Vec<String> = status["files"][0]["uris"]
                .as_array()
                .into_iter()
                .flatten()
                .filter_map(|u| u["uri"].as_str().map(str::to_string))
                .collect();
            if list.is_empty() {
                return Err("This download has no address to try again".into());
            }
            list
        };

        self.move_in_engine(gid, &uris, &o).await.map_err(|e| match e {
            CallError::Rejected(m) => plain_error(&m),
            CallError::Uncertain(_) => "The engine's answer was lost; it goes on by itself if the add arrived".into(),
        })
    }
}

pub(super) fn job_for(id: String, mut h: Handed, had: u64, dir: &Path, name: &str, mut options: Map<String, Value>, next: Next) -> Job {
    if matches!(next, Next::RestartFromZero) {
        h.restart_416_used = true;
    } else if matches!(next, Next::Restart | Next::Mirror(_) | Next::BadPage(Some(_), _)) {
        h.restart_416_used = false;
    }
    if matches!(next, Next::Restart) {
        (h.busy, h.silent) = (0, 0);
    }
    let mirror = match next {
        Next::Restart if h.mirrors.several() => {
            h.mirrors.restart();
            Some(0)
        }
        Next::Mirror(to) => Some(to),
        Next::BadPage(to, keep) => {
            if keep {
                // The path still exists or could not be verified; don't overwrite or resume it.
                for (key, value) in [("continue", "false"), ("allow-overwrite", "false"), ("auto-file-renaming", "true")] {
                    options.insert(key.into(), json!(value));
                }
            }
            to
        }
        _ => None,
    };
    let (why, direct, nameless) = (h.note.clone(), matches!(h.source, super::Source::Direct { .. }), h.key.is_empty() && had == 0);
    let reason = matches!(next, Next::BadPage(None, _)).then(|| h.mirrors.words());
    let mut job = Job::replacement(id, h, had, dir, name, options, mirror);
    if let Next::Later(seconds) = next {
        (job.after, job.note, job.unnamed) = (now() + seconds, why, direct && nameless);
    }
    if let Some(reason) = reason {
        job.fail(reason);
    }
    job
}

impl Store {
    pub(super) fn replace_handed(&mut self, gid: &str, make: impl FnOnce(Handed) -> Job, save: impl FnOnce(&Self) -> Result<(), String>) -> Result<(), String> {
        let old = self.downloads.remove(gid).ok_or("This download is no longer waiting for a replacement")?;
        self.jobs.push(make(old.clone()));
        self.replaced.insert(gid.to_string());
        if let Err(e) = save(self) {
            self.jobs.pop();
            self.replaced.remove(gid);
            self.downloads.insert(gid.to_string(), old);
            return Err(e);
        }
        Ok(())
    }

    pub(super) fn note_moved(&mut self, old: &str, new: &str) {
        let at = now();
        self.moved.retain(|_, (_, since)| at.saturating_sub(*since) < RECENT);
        for (to, since) in self.moved.values_mut().filter(|(to, _)| to == old) {
            (*to, *since) = (new.to_string(), at);
        }
        self.moved.insert(old.to_string(), (new.to_string(), at));
    }

    /// The row as it is now goes on under its new id, with every mirror that came to it meanwhile.
    fn commit_move(&mut self, old: &str, new: &str) -> bool {
        if self.moving.remove(old).is_none() {
            return false;
        }
        self.replaced.insert(old.to_string());
        if let Some(mut h) = self.downloads.remove(old) {
            (h.at, h.renewing) = (now(), false);
            if h.note.is_empty() || h.note.starts_with("No fresh link") {
                h.note = "Fresh link".into();
            } else if !h.note.ends_with("resh link") {
                h.note.push_str(", fresh link");
            }
            self.downloads.insert(new.to_string(), h);
        }
        self.note_moved(old, new);
        true
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn store() -> Store {
        serde_json::from_value(json!({ "downloads": { "old": { "source": { "kind": "direct", "url": "https://a.example/f" }, "note": "a.example" } } })).unwrap()
    }

    #[test]
    fn a_replaced_row_stays_marked_until_the_engine_let_go_of_it() {
        let mut s = store();
        let make = |h: Handed| job_for("job-1".into(), h, 0, Path::new("out"), "f", Map::new(), Next::Restart);
        s.replace_handed("old", make, |_| Ok(())).unwrap();
        assert!(s.replaced.contains("old") && !s.downloads.contains_key("old") && s.jobs.len() == 1);
        // Also over a restart: Resume all must not start it a second time.
        let s: Store = serde_json::from_value(serde_json::to_value(&s).unwrap()).unwrap();
        assert!(s.replaced.contains("old"));
    }

    #[test]
    fn an_unsaved_replacement_leaves_the_row_as_it_was() {
        let mut s = store();
        let make = |h: Handed| job_for("job-1".into(), h, 0, Path::new("out"), "f", Map::new(), Next::Restart);
        assert!(s.replace_handed("old", make, |_| Err("disk full".into())).is_err());
        assert!(s.replaced.is_empty() && s.downloads.contains_key("old") && s.jobs.is_empty());
    }

    #[test]
    fn a_row_moves_with_what_came_to_it_meanwhile() {
        let mut s = store();
        s.moving.insert("old".into(), Moving { to: "new".into(), since: 5 });
        // What was written down before the add is there after a crash.
        let mut s: Store = serde_json::from_value(serde_json::to_value(&s).unwrap()).unwrap();
        assert_eq!((s.moving["old"].to.as_str(), s.moving["old"].since), ("new", 5));
        s.downloads.get_mut("old").unwrap().size = 7;
        assert!(s.commit_move("old", "new") && !s.commit_move("old", "new"));
        assert_eq!((s.downloads["new"].size, s.downloads["new"].note.as_str()), (7, "a.example, fresh link"));
        assert!(!s.downloads.contains_key("old") && s.replaced.contains("old") && s.moving.is_empty());
        assert_eq!(s.moved["old"].0, "new");
        // An older list is led to the newest id.
        s.note_moved("new", "newer");
        assert_eq!((s.moved["old"].0.as_str(), s.moved["new"].0.as_str()), ("newer", "newer"));
    }

    #[test]
    fn chosen_ids_are_the_engines_kind_and_below_its_own() {
        let id = engine_id();
        assert!(id.len() == 16 && u64::from_str_radix(&id, 16).is_ok_and(|n| (1 << 40..1 << 50).contains(&n)) && id != engine_id());
        assert!((1u64 << 50) < now() << 20);
        assert!(not_there("RPC aria2.tellStatus error: GID 00ab is not found") && !not_there("Internal error"));
    }
}
