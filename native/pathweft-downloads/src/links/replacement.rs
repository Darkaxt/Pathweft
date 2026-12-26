//! A stopped engine row has one replacement owner until the queue is durable.

use super::mirrors::folder_and_name;
use super::engine::done;
use super::{Handed, Job, Links, Store, plain_error};
use crate::rpc_client::CallError;
use serde_json::{Map, Value, json};
use std::path::Path;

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

/// Rows Byparr or a site's sign-in replaced.
static REPLACED: std::sync::Mutex<Vec<String>> = std::sync::Mutex::new(Vec::new());

pub(super) fn note_replaced(gid: &str) {
    REPLACED.lock().unwrap_or_else(|e| e.into_inner()).push(gid.to_string());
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
        (!self.store().replaced.contains(gid)).then_some(mine)
    }

    /// Takes the engine's row of a replaced download away. Until that is certain the row counts for nothing: it is not shown, not
    /// tried again and no finished download.
    pub(super) async fn drop_result(&self, gid: &str) {
        let gone = self.rpc.remove_download_result(gid).await.is_ok()
            || matches!(self.rpc.call_checked("aria2.tellStatus", vec![json!(gid)]).await, Err(CallError::Rejected(_)));
        if gone && self.store().replaced.remove(gid) {
            self.share_owned();
            let _ = self.save();
        }
    }

    /// The rows that could not be taken away when they were replaced.
    pub(super) async fn drop_replaced(&self) {
        let by_modules: Vec<String> = std::mem::take(&mut *REPLACED.lock().unwrap_or_else(|e| e.into_inner()));
        if !by_modules.is_empty() {
            self.store().replaced.extend(by_modules);
            let _ = self.save();
        }
        let left: Vec<String> = self.store().replaced.iter().cloned().collect();
        for gid in left {
            // One that is being replaced this moment is taken away there.
            if !self.again.lock().unwrap_or_else(|e| e.into_inner()).contains(&gid) {
                self.drop_result(&gid).await;
            }
        }
    }

    /// Queue the replacement before changing program IDs or removing the old engine result.
    pub(super) async fn back_to_waiting(&self, gid: &str, had: u64, dir: &Path, name: &str, options: Map<String, Value>, next: Next) -> Result<String, String> {
        let id = super::new_id();
        self.store().replace_handed(gid, |h| job_for(id.clone(), h, had, dir, name, options, next),
            |s| crate::modules::write_json_atomic(&self.dir.join("links.json"), s))?;
        self.programs.moved(gid, &id);
        if matches!(next, Next::BadPage(None, _)) {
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
        let mut o = self.kept_options(gid).await;

        // A download that came from a resolver or TorBox asks its source for a fresh link even
        // when its one automatic DL-16 try was already used.
        let handed = self.store().downloads.get(gid).cloned();
        if handed.is_some() {
            let (dir, name) = folder_and_name(&status).ok_or("The download's file path is unknown")?;
            return self.back_to_waiting(gid, done(&status), &dir, &name, o, Next::Restart).await;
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

        let new_gid = self.rpc.add_uri(&uris, &o).await.map_err(|e| match e {
            CallError::Rejected(m) => plain_error(&m),
            CallError::Uncertain(_) => "The engine's answer was lost".into(),
        })?;
        self.programs.moved(gid, &new_gid);
        self.store().replaced.insert(gid.to_string());
        let _ = self.save();
        self.drop_result(gid).await;
        let _ = self.rpc.save_session().await;
        Ok(new_gid)
    }
}

pub(super) fn job_for(id: String, mut h: Handed, had: u64, dir: &Path, name: &str, mut options: Map<String, Value>, next: Next) -> Job {
    if matches!(next, Next::RestartFromZero) {
        h.restart_416_used = true;
    } else if matches!(next, Next::Restart | Next::Mirror(_) | Next::BadPage(Some(_), _)) {
        h.restart_416_used = false;
    }
    if matches!(next, Next::Restart) {
        h.busy = 0;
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
        (job.after, job.note, job.unnamed) = (super::now() + seconds, why, direct && nameless);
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
}
