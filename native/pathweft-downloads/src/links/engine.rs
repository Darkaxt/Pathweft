//! From a stored source to the engine: direct links are asked for, handed over, renewed when they stop working (DL-16) and
//! added once more when the user says so (DL-26).

use super::{Handed, Job, Links, Source, Step, Work, key_of, now, options, path_key, plain_error, unique};
use crate::modules::byparr::http_status;
use crate::modules::preserved_download_options;
use crate::resolver::{host_by_id, text};
use crate::resolver::hosts::Direct;
use crate::resolver::web::{RealWeb, Req, Web, is_page};
use crate::rpc_client::CallError;
use serde_json::{Map, Value, json};
use std::collections::HashSet;
use std::path::{Path, PathBuf};
use url::Url;

impl Links {
    /// DL-26: "Try again" on a failed download (`pathweft.again`).
    pub async fn try_again(&self, gid: &str) -> Result<String, String> {
        if !self.again.lock().unwrap_or_else(|e| e.into_inner()).insert(gid.to_string()) {
            return Err("This download is being added again already".into());
        }
        let done = self.add_again(gid).await;
        self.again.lock().unwrap_or_else(|e| e.into_inner()).remove(gid);
        done
    }

    async fn add_again(&self, gid: &str) -> Result<String, String> {
        let status = self.rpc.tell_status(gid).await?;
        if status["status"] != "error" {
            return Err("Only a failed download can be tried again".into());
        }
        let old_opts = self.rpc.get_option(gid).await.unwrap_or_default();
        let global_opts = self.rpc.get_global_option().await.unwrap_or_default();

        // A download that came from a resolver or TorBox asks its source for a fresh link even
        // when its one automatic DL-16 try was already used.
        // Taken out first: the lock must not be held while the source is asked.
        let handed = self.store().downloads.get(gid).cloned();
        if let Some(h) = handed {
            let path = status["files"][0]["path"]
                .as_str()
                .map(PathBuf::from)
                .ok_or_else(|| "The download's file path is unknown".to_string())?;
            let (Some(dir), Some(name)) = (path.parent(), path.file_name().and_then(|n| n.to_str())) else {
                return Err("The download's file path is unknown".into());
            };
            let (direct, web) = self.direct(&h.source, h.password.as_deref()).await.map_err(|(e, _)| e)?;
            let plain = old_opts.get("follow-torrent").and_then(Value::as_str) == Some("false");
            let o = with_own_options(preserved_download_options(&old_opts, &global_opts), self.engine_options(dir, name, plain, &direct, &web, &h.source));
            let new_gid = self.rpc.add_uri(&[direct.url], &o).await.map_err(|e| match e {
                CallError::Rejected(m) => plain_error(&m),
                CallError::Uncertain(_) => "The engine's answer was lost".into(),
            })?;
            let _ = self.rpc.remove_download_result(gid).await;
            {
                let mut s = self.store();
                s.downloads.remove(gid);
                s.downloads.insert(new_gid.clone(), Handed { refreshed: true, ..h });
            }
            self.share_owned();
            let _ = self.save();
            let _ = self.rpc.save_session().await;
            return Ok(new_gid);
        }

        let mut o = preserved_download_options(&old_opts, &global_opts);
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
        let _ = self.rpc.remove_download_result(gid).await;
        let _ = self.rpc.save_session().await;
        Ok(new_gid)
    }

    pub(super) async fn find_download(&self, dir: &Path, name: &str) -> Result<Option<String>, String> {
        let wanted = path_key(dir, name);
        Ok(self.everything().await?.iter().find(|d| d["files"][0]["path"].as_str().is_some_and(|p| key_of(p) == wanted)).and_then(|d| d["gid"].as_str().map(str::to_string)))
    }

    pub(super) fn handed(&self, job: &Job, gid: String) {
        let Work::File { source } = &job.work else { return };
        let note = if matches!(source, Source::TorBox { .. }) { "Through TorBox" } else { "" };
        {
            let mut s = self.store();
            s.jobs.retain(|j| j.id != job.id);
            s.downloads.insert(gid, Handed { source: source.clone(), note: note.into(), refreshed: false, password: job.password.clone() });
        }
        self.share_owned();
    }

    async fn direct(&self, source: &Source, password: Option<&str>) -> Result<(Direct, RealWeb), (String, Option<u64>)> {
        let web = self.web();
        match source {
            Source::Host { host, page } => {
                let h = host_by_id(host).ok_or(("This host is no longer supported".to_string(), None))?;
                let url = Url::parse(page).map_err(|_| ("The stored address is damaged".to_string(), None))?;
                h.direct(&web, &url, password).await.map(|d| (d, web)).map_err(|e| (format!("{}: {e}", h.name()), None))
            }
            Source::TorBox { section, id, file } => {
                let t = self.torbox_account().ok_or(("TorBox has no key in Settings".to_string(), None))?;
                let url = t.link(*section, *id, *file).await.map_err(|e| (e.message, e.retry.or(e.unreachable.then_some(30))))?;
                Ok((Direct { url, ..Default::default() }, web))
            }
        }
    }

    fn engine_options(&self, dir: &Path, name: &str, plain: bool, direct: &Direct, web: &RealWeb, source: &Source) -> Map<String, Value> {
        let mut o = options(dir, plain);
        o.insert("out".into(), json!(name));
        let own_agent = direct.headers.iter().find(|(n, _)| n.eq_ignore_ascii_case("user-agent")).map(|(_, v)| v.clone());
        let mut headers: Vec<String> = direct.headers.iter().filter(|(n, _)| !n.eq_ignore_ascii_case("user-agent")).map(|(n, v)| format!("{n}: {v}")).collect();
        if matches!(source, Source::Host { .. }) {
            o.insert("user-agent".into(), json!(own_agent.unwrap_or_else(|| web.user_agent(&direct.url))));
            if let Some(c) = web.cookie_header(&direct.url) {
                headers.push(format!("Cookie: {c}"));
            }
        }
        if !headers.is_empty() {
            o.insert("header".into(), json!(headers));
        }
        if let Some(n) = direct.connections {
            let n = u32::from(n).min(self.settings().connections_per_server).max(1).to_string();
            o.insert("max-connection-per-server".into(), json!(n));
            o.insert("split".into(), json!(n));
        }
        o
    }

    /// Gives the engine the next files while it has free places, so their links are fresh.
    pub(super) async fn hand_over(&self) {
        let ready = |j: &&Job| matches!(j.work, Work::File { .. }) && j.step == Step::Waiting && !j.paused && j.after <= now();
        if !self.store().jobs.iter().any(|j| ready(&j)) {
            return;
        }
        let (Ok(active), Ok(waiting)) = (self.rpc.tell_active().await, self.rpc.tell_waiting_all().await) else { return };
        let busy = active.len() + waiting.iter().filter(|d| d["status"] == "waiting").count();
        for _ in busy..self.settings().max_concurrent.max(1) as usize {
            let Some(mut job) = self.store().jobs.iter().find(ready).cloned() else { return };
            let work = job.work.clone();
            let Work::File { source } = &work else { return };
            let (direct, web) = match self.direct(source, job.password.as_deref()).await {
                Ok(d) => d,
                Err((message, retry)) => {
                    self.edit(&job.id, |j| {
                        j.tries += 1;
                        j.note = message;
                        match retry { Some(s) if j.tries < 10 => j.after = now() + s, _ => j.step = Step::Failed }
                    });
                    let _ = self.save();
                    continue;
                }
            };
            let host = matches!(source, Source::Host { .. });
            let answer = if host || job.unnamed { web.send(Req { headers: direct.headers.clone(), ..Req::get(&direct.url).file_headers() }).await.ok() } else { None };
            // A site that is out of quota or changed its pages sends a page with "200 OK": it must not end up under the file's name.
            if host && answer.as_ref().is_some_and(|a| a.ok() && is_page(a)) && !job.name.to_ascii_lowercase().contains(".htm") {
                self.edit(&job.id, |j| { j.step = Step::Failed; j.note = "The site sent a page instead of the file".into(); });
                let _ = self.save();
                continue;
            }
            if job.unnamed {
                let wanted = direct.name.clone().or_else(|| answer.as_ref().and_then(text::name_from_answer)).map(|n| text::safe_name(&n));
                if let Some(n) = wanted {
                    let mut s = self.store();
                    let mut taken = s.jobs.iter().filter(|j| j.id != job.id).map(|j| path_key(&j.dir, &j.name)).collect();
                    job.name = unique(&mut taken, &job.dir, &n);
                    if let Some(j) = s.jobs.iter_mut().find(|j| j.id == job.id) { j.name = job.name.clone(); j.unnamed = false; }
                }
            }
            // Removed or paused while the link was asked for.
            let mut still = false;
            self.edit(&job.id, |j| if !j.paused { j.step = Step::Adding; still = true; });
            if !still {
                continue;
            }
            // Written first: a crash between here and the engine's answer must not add it twice.
            if self.save().is_err() {
                self.edit(&job.id, |j| { j.step = Step::Waiting; j.after = now() + 30; j.note = "The service could not write its files".into(); });
                return;
            }
            let mut o = self.engine_options(&job.dir, &job.name, job.plain, &direct, &web, source);
            if !job.options.is_empty() {
                let existing_headers: Vec<String> = o
                    .remove("header")
                    .and_then(|v| v.as_array().cloned())
                    .unwrap_or_default()
                    .into_iter()
                    .filter_map(|v| v.as_str().map(str::to_string))
                    .collect();
                merge_plan_options(&mut o, &job.options, existing_headers, false);
            }
            let outcome = match self.rpc.add_uri(&[direct.url.clone()], &o).await {
                Ok(gid) => {
                    if job.start == "next" {
                        let _ = self.rpc.change_position(&gid, 0, "POS_SET").await;
                    }
                    Ok(gid)
                }
                Err(CallError::Rejected(e)) => Err(plain_error(&e)),
                Err(CallError::Uncertain(_)) => match self.find_download(&job.dir, &job.name).await {
                    Ok(Some(gid)) => Ok(gid),
                    _ => Err("The engine's answer was lost; look at the list before trying again".into()),
                },
            };
            match outcome {
                Ok(gid) => self.handed(&job, gid),
                Err(e) => self.edit(&job.id, |j| { j.step = Step::Failed; j.note = e; }),
            }
            let _ = self.save();
            let _ = self.rpc.save_session().await;
        }
    }

    /// DL-16: a download whose link stopped working gets one new link and goes on with what it has.
    pub(super) async fn freshen(&self) {
        if self.store().downloads.values().all(|d| d.refreshed) {
            return;
        }
        let Ok(stopped) = self.rpc.tell_stopped_all().await else { return };
        // A finished one needs no fresh link any more, and with none left the engine is not asked again.
        for d in stopped.iter().filter(|d| d["status"] == "complete") {
            if let Some(h) = self.store().downloads.get_mut(d["gid"].as_str().unwrap_or("")) { h.refreshed = true; }
        }
        for d in stopped.iter().filter(|d| d["status"] == "error") {
            let gid = d["gid"].as_str().unwrap_or("");
            let Some(h) = self.store().downloads.get(gid).filter(|h| !h.refreshed).cloned() else { continue };
            if !matches!(http_status(d["errorMessage"].as_str().unwrap_or("")), Some(401 | 403 | 404 | 410)) {
                continue;
            }
            let Some(path) = d["files"][0]["path"].as_str().map(PathBuf::from) else { continue };
            let (Some(dir), Some(name)) = (path.parent(), path.file_name().and_then(|n| n.to_str())) else { continue };
            // Its one try is used up before it is made: a crash cannot turn into a second one.
            if let Some(h) = self.store().downloads.get_mut(gid) { h.refreshed = true; }
            if self.save().is_err() {
                continue;
            }
            let outcome = match self.direct(&h.source, h.password.as_deref()).await {
                Ok((direct, web)) => {
                    let old_opts = self.rpc.get_option(gid).await.unwrap_or_default();
                    let global_opts = self.rpc.get_global_option().await.unwrap_or_default();
                    let plain = old_opts.get("follow-torrent").and_then(Value::as_str) == Some("false");
                    let o = with_own_options(preserved_download_options(&old_opts, &global_opts), self.engine_options(dir, name, plain, &direct, &web, &h.source));
                    self.rpc.add_uri(&[direct.url.clone()], &o).await.map_err(|e| match e { CallError::Rejected(e) => plain_error(&e), CallError::Uncertain(_) => "the engine's answer was lost".into() })
                }
                Err((e, _)) => Err(e),
            };
            match outcome {
                Ok(new) => {
                    let _ = self.rpc.remove_download_result(gid).await;
                    let note = if h.note.is_empty() { "Fresh link".into() } else { format!("{}, fresh link", h.note) };
                    let mut s = self.store();
                    s.downloads.remove(gid);
                    s.downloads.insert(new, Handed { note, refreshed: true, ..h });
                }
                Err(e) => if let Some(h) = self.store().downloads.get_mut(gid) { h.note = format!("No fresh link: {e}") },
            }
            self.share_owned();
            let _ = self.save();
            let _ = self.rpc.save_session().await;
        }
    }

    pub(super) async fn forget_gone(&self) {
        let Ok(all) = self.everything().await else { return };
        let there: HashSet<&str> = all.iter().filter_map(|d| d["gid"].as_str()).collect();
        let before = self.store().downloads.len();
        self.store().downloads.retain(|g, _| there.contains(g.as_str()));
        if self.store().downloads.len() != before {
            self.share_owned();
            let _ = self.save();
        }
    }
}

/// A download's own options with what its source gives now on top. Headers typed for it stay; one the source gives again, and an
/// old cookie, do not.
fn with_own_options(mut own: Map<String, Value>, fresh: Map<String, Value>) -> Map<String, Value> {
    let lines = |v: Option<Value>| -> Vec<String> {
        match v {
            Some(Value::String(s)) => s.lines().map(str::to_string).collect(),
            Some(Value::Array(a)) => a.iter().filter_map(Value::as_str).map(str::to_string).collect(),
            _ => Vec::new(),
        }
    };
    let name = |line: &str| line.split(':').next().unwrap_or("").trim().to_ascii_lowercase();
    let old = lines(own.remove("header"));
    own.extend(fresh);
    let mut headers = lines(own.remove("header"));
    let given: HashSet<String> = headers.iter().map(|h| name(h)).chain(["cookie".to_string()]).collect();
    headers.extend(old.into_iter().filter(|h| !h.trim().is_empty() && !given.contains(&name(h))));
    if !headers.is_empty() {
        own.insert("header".into(), json!(headers));
    }
    own
}

/// Merge per-download options from `addResolved` into `target`, preserving resolver headers (DL-26).
pub(super) fn merge_plan_options(
    target: &mut Map<String, Value>,
    extra: &Map<String, Value>,
    mut resolver_headers: Vec<String>,
    single_link: bool,
) {
    for (k, v) in extra {
        if k == "out" && !single_link {
            continue;
        }
        if k == "header" {
            match v {
                Value::String(s) => {
                    for line in s.lines().filter(|l| !l.trim().is_empty()) {
                        resolver_headers.push(line.to_string());
                    }
                }
                Value::Array(arr) => {
                    for item in arr {
                        if let Some(s) = item.as_str().filter(|l| !l.trim().is_empty()) {
                            resolver_headers.push(s.to_string());
                        }
                    }
                }
                _ => {}
            }
            continue;
        }
        target.insert(k.clone(), v.clone());
    }
    if !resolver_headers.is_empty() {
        target.insert("header".into(), json!(resolver_headers));
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn typed_headers_stay_and_the_source_wins() {
        let own = Map::from_iter([
            ("header".to_string(), json!("X-Mine: 1\nCookie: old=1\nReferer: a")),
            ("max-download-limit".to_string(), json!("5")),
        ]);
        let fresh = Map::from_iter([("header".to_string(), json!(["Referer: b", "Cookie: new=1"])), ("out".to_string(), json!("n"))]);
        let o = with_own_options(own, fresh);
        assert_eq!(o["header"], json!(["Referer: b", "Cookie: new=1", "X-Mine: 1"]));
        assert_eq!((o["max-download-limit"].as_str(), o["out"].as_str()), (Some("5"), Some("n")));
    }
}
