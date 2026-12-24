//! From a stored source to the engine: direct links are asked for, handed over, renewed when they stop working (DL-16) and
//! added once more when the user says so (DL-26).

use super::{Store, Handed, Job, Links, PendingCaptcha, Source, Step, Work, key_of, now, options, path_key, plain_error, unique};
use crate::modules::byparr::http_status;
use crate::modules::preserved_download_options;
use crate::resolver::hosts::{CaptchaSpec, Direct, DirectHooks, Refusal};
use crate::resolver::web::{RealWeb, Req, Web, is_page};
use crate::resolver::{host_by_id, text};
use crate::rpc_client::CallError;
use async_trait::async_trait;
use base64::Engine;
use serde_json::{Map, Value, json};
use std::collections::HashSet;
use std::path::{Path, PathBuf};
use std::sync::Arc;
use std::time::Duration;
use tokio::sync::{oneshot, watch};
use url::Url;

const CAPTCHA_TIMEOUT: Duration = Duration::from_secs(300);

/// A job's place in `Links::in_flight`, given back however its hand-over ends.
struct Flight {
    links: Arc<Links>,
    job_id: String,
}

impl Drop for Flight {
    fn drop(&mut self) {
        self.links.in_flight.lock().unwrap_or_else(|e| e.into_inner()).remove(&self.job_id);
        self.links.wake.notify_one();
    }
}

struct JobHooks {
    links: Arc<Links>,
    job_id: String,
    cancel: watch::Receiver<bool>,
}

#[async_trait]
impl DirectHooks for JobHooks {
    async fn wait(&self, host_name: &str, seconds: u32, _why: Option<&str>) -> Result<(), Refusal> {
        let mut cancel = self.cancel.clone();
        for remaining in (1..=seconds).rev() {
            if *cancel.borrow() {
                return Err(Refusal::Other("Cancelled".into()));
            }
            // Updated in memory only; never written to disk every second.
            self.links.edit(&self.job_id, |j| j.note = format!("{host_name}: {remaining} s"));
            tokio::select! {
                _ = tokio::time::sleep(Duration::from_secs(1)) => {}
                _ = cancel.changed() => return Err(Refusal::Other("Cancelled".into())),
            }
        }
        self.links.edit(&self.job_id, |j| j.note.clear());
        Ok(())
    }

    async fn captcha(
        &self,
        host_id: &str,
        host_name: &str,
        spec: CaptchaSpec,
        web: &dyn Web,
    ) -> Result<String, Refusal> {
        let mut cancel = self.cancel.clone();
        if *cancel.borrow() {
            return Err(Refusal::Other("Cancelled".into()));
        }
        let image_data = if spec.kind == "image" {
            if let Some(img_url) = spec.image.as_deref() {
                let resp = web
                    .send(Req::get(img_url))
                    .await
                    .map_err(|e| Refusal::Other(format!("Could not fetch CAPTCHA image: {e}")))?;
                if !resp.ok() {
                    return Err(Refusal::Other(format!("CAPTCHA image answered HTTP {}", resp.status)));
                }
                Some(base64::engine::general_purpose::STANDARD.encode(&resp.body))
            } else {
                None
            }
        } else {
            None
        };
        let cap_id = format!("cap-{}", hex::encode(rand::random::<[u8; 6]>()));
        let (tx, rx) = oneshot::channel();
        let user_agent = web.user_agent(spec.page.as_deref().unwrap_or(""));
        {
            let mut list = self.links.captchas.lock().unwrap_or_else(|e| e.into_inner());
            list.push(PendingCaptcha {
                id: cap_id.clone(),
                job: self.job_id.clone(),
                host: host_id.to_string(),
                name: host_name.to_string(),
                kind: spec.kind,
                site_key: spec.site_key,
                page: spec.page,
                action: spec.action,
                invisible: spec.invisible,
                image_data,
                text: spec.text,
                user_agent,
                asked_at: now(),
                tx: Some(tx),
            });
        }
        self.links.edit(&self.job_id, |j| j.note = "Answer the CAPTCHA".into());
        if let Some(event) = self.links.ask_event.get() {
            crate::win::signal_event(event);
        }

        let res = tokio::select! {
            ans = rx => match ans {
                Ok(Some(token)) => Ok(token),
                _ => Err(Refusal::Other("The CAPTCHA was not answered".into())),
            },
            _ = tokio::time::sleep(CAPTCHA_TIMEOUT) => {
                Err(Refusal::Other("The CAPTCHA was not answered".into()))
            }
            _ = cancel.changed() => {
                Err(Refusal::Other("Cancelled".into()))
            }
        };
        self.links.captchas.lock().unwrap_or_else(|e| e.into_inner()).retain(|c| c.id != cap_id);
        self.links.edit(&self.job_id, |j| j.note.clear());
        res
    }
}

async fn cancelled(cancel: &mut watch::Receiver<bool>) {
    if cancel.wait_for(|c| *c).await.is_err() {
        std::future::pending::<()>().await; // nobody is left to cancel it
    }
}

/// Why a source gave no link: the text for the row, when to ask again, and the name that has no usable address (DL-32).
#[derive(Default)]
struct NotGiven {
    message: String,
    retry: Option<u64>,
    unresolved: Option<String>,
}

impl From<String> for NotGiven {
    fn from(message: String) -> Self {
        Self { message, ..Default::default() }
    }
}

/// No link was given. A host that names a time ("one download at a time, wait 5 minutes") is asked again however often it says so
/// (HOST-04); other sources get ten tries.
fn not_given(j: &mut Job, NotGiven { message, retry, unresolved }: NotGiven, host: bool) {
    j.note = message;
    j.unresolved = unresolved.unwrap_or_default();
    if !(host && retry.is_some()) {
        j.tries += 1;
    }
    match retry {
        Some(s) if j.tries < 10 => j.after = now() + s.max(5),
        _ => j.step = Step::Failed,
    }
}

impl Links {
    /// DL-34: Resume. A failed download starts again with what it has of its file. Gives the id it has from now on.
    pub async fn resume(&self, id: &str) -> Result<String, String> {
        const GONE: &str = "It is no longer in the list as it was; look at the list again";
        if id.starts_with("job-") {
            return if self.pause(Some(id), false) > 0 { Ok(id.into()) } else { Err(GONE.into()) };
        }
        let status = self.rpc.call_checked("aria2.tellStatus", vec![json!(id)]).await.map_err(|e| match e {
            CallError::Rejected(_) => GONE,
            CallError::Uncertain(_) => "The engine did not answer",
        })?;
        match status["status"].as_str() {
            Some("error") => return self.try_again(id).await,
            Some("complete") => return Err("This download is complete".into()),
            Some("removed") => return Err(GONE.into()),
            Some("paused") => self.engine_does("aria2.unpause", id).await?,
            _ => {}
        }
        let _ = self.rpc.save_session().await;
        Ok(id.into())
    }

    /// DL-34: Resume all: what is paused and what failed. Gives what could not be started, with its name.
    pub async fn resume_all(&self) -> Result<Vec<String>, String> {
        self.pause(None, false);
        self.rpc.call_checked("aria2.unpauseAll", vec![]).await.map_err(|e| match e {
            CallError::Rejected(m) => plain_error(&m),
            CallError::Uncertain(_) => "The engine's answer was lost; look at the list".into(),
        })?;
        let mut errors = Vec::new();
        for d in self.rpc.tell_stopped_all().await?.iter().filter(|d| d["status"] == "error") {
            if let Err(e) = self.try_again(d["gid"].as_str().unwrap_or("")).await {
                let path = d["files"][0]["path"].as_str().unwrap_or("");
                let name = Path::new(path).file_name().and_then(|n| n.to_str()).unwrap_or("A download");
                errors.push(format!("{name}: {e}"));
            }
        }
        let _ = self.rpc.save_session().await;
        Ok(errors)
    }

    /// DL-26: "Try again" on a failed download.
    pub(super) async fn try_again(&self, gid: &str) -> Result<String, String> {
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
        let handed = self.store().downloads.get(gid).cloned();
        if let Some(h) = handed {
            let path = status["files"][0]["path"]
                .as_str()
                .map(PathBuf::from)
                .ok_or_else(|| "The download's file path is unknown".to_string())?;
            let (Some(dir), Some(name)) = (path.parent(), path.file_name().and_then(|n| n.to_str())) else {
                return Err("The download's file path is unknown".into());
            };
            return Ok(self.back_to_waiting(gid, h, done(&status), dir, name, preserved_download_options(&old_opts, &global_opts)).await);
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
        self.programs.moved(gid, &new_gid);
        let _ = self.rpc.remove_download_result(gid).await;
        let _ = self.rpc.save_session().await;
        Ok(new_gid)
    }

    /// A download asks for its new link as a waiting row again, where a wait, a CAPTCHA (HOST-04, HOST-05) or an error is shown,
    /// and goes on with the file it has. Gives the row's id.
    async fn back_to_waiting(&self, gid: &str, h: Handed, had: u64, dir: &Path, name: &str, options: Map<String, Value>) -> String {
        let id = super::new_id();
        let plain = options.get("follow-torrent").and_then(Value::as_str) == Some("false");
        {
            let mut s = self.store();
            s.downloads.remove(gid);
            s.jobs.push(Job { id: id.clone(), work: Work::File { source: h.source }, name: name.into(), size: 0, dir: dir.into(), unnamed: false, plain, step: Step::Waiting, note: String::new(), paused: false, cached: false, remote: None, hash: String::new(), after: 0, tries: 0, since: now(), progress: 0.0, speed: 0, selected_paths: Vec::new(), options, start: String::new(), again: true, had, unresolved: String::new(), password: h.password });
        }
        self.programs.moved(gid, &id);
        let _ = self.save();
        let _ = self.rpc.remove_download_result(gid).await;
        self.share_owned();
        let _ = self.rpc.save_session().await;
        self.wake.notify_one();
        id
    }

    pub(super) async fn find_download(&self, dir: &Path, name: &str) -> Result<Option<String>, String> {
        let wanted = path_key(dir, name);
        Ok(self.everything().await?.iter().find(|d| d["files"][0]["path"].as_str().is_some_and(|p| key_of(p) == wanted)).and_then(|d| d["gid"].as_str().map(str::to_string)))
    }

    pub(super) fn handed(&self, job: &Job, gid: String) {
        let Work::File { source } = &job.work else { return };
        let note = if matches!(source, Source::TorBox { .. }) { "Through TorBox" } else if job.again { "Fresh link" } else { "" };
        {
            let mut s = self.store();
            s.jobs.retain(|j| j.id != job.id);
            s.downloads.insert(gid.clone(), Handed { source: source.clone(), note: note.into(), refreshed: job.again, had: job.had, password: job.password.clone() });
        }
        self.programs.moved(&job.id, &gid);
        self.share_owned();
    }

    async fn direct(
        &self,
        source: &Source,
        password: Option<&str>,
        hooks: Option<Arc<dyn DirectHooks>>,
    ) -> Result<(Direct, RealWeb), NotGiven> {
        let web = self.web();
        match source {
            Source::Host { host, page } => {
                let web = web.public(); // DL-13
                crate::resolver::ext::registry().refresh_if_changed();
                let h = host_by_id(host).ok_or_else(|| "This host is no longer supported".to_string())?;
                let url = Url::parse(page).map_err(|_| "The stored address is damaged".to_string())?;
                let name = h.name_at(&url);
                let direct = h.direct_with(&web, &url, password, hooks).await.map_err(|e| match e {
                    Refusal::Retry(secs, msg) => NotGiven { message: format!("{name}: {msg}"), retry: Some(u64::from(secs)), unresolved: web.unresolved() },
                    other => NotGiven { message: format!("{name}: {other}"), retry: None, unresolved: web.unresolved() },
                })?;
                web.refuse_private(&direct.url).await.map_err(|e| NotGiven { message: format!("{name}: {e}"), retry: None, unresolved: web.unresolved() })?;
                Ok((direct, web))
            }
            Source::TorBox { section, id, file } => {
                let t = self.torbox_account().ok_or_else(|| "TorBox has no key in Settings".to_string())?;
                let url = t.link(*section, *id, *file).await.map_err(|e| NotGiven { retry: e.retry.or(e.unreachable.then_some(30)), message: e.message, unresolved: None })?;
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
    /// Each job runs `direct` in its own task so waits and CAPTCHAs never block other jobs.
    pub(super) async fn hand_over(self: &Arc<Self>) {
        let in_flight: HashSet<String> = self
            .in_flight
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .keys()
            .cloned()
            .collect();
        let ready = |j: &&Job| {
            matches!(j.work, Work::File { .. })
                && j.step == Step::Waiting
                && !j.paused
                && j.after <= now()
                && !in_flight.contains(&j.id)
        };
        if !self.store().jobs.iter().any(|j| ready(&j)) {
            return;
        }
        let (Ok(active), Ok(waiting)) = (self.rpc.tell_active().await, self.rpc.tell_waiting_all().await) else { return };
        let busy = active.len() + waiting.iter().filter(|d| d["status"] == "waiting").count() + in_flight.len();
        let limit = self.settings().max_concurrent.max(1) as usize;
        if busy >= limit {
            return;
        }
        let mut to_start = Vec::new();
        {
            let s = self.store();
            for j in s.jobs.iter().filter(|j| ready(j)) {
                if busy + to_start.len() >= limit {
                    break;
                }
                to_start.push(j.clone());
            }
        }
        for job in to_start {
            let (cancel_tx, cancel_rx) = watch::channel(false);
            {
                let mut map = self.in_flight.lock().unwrap_or_else(|e| e.into_inner());
                if map.contains_key(&job.id) {
                    continue;
                }
                map.insert(job.id.clone(), cancel_tx);
            }
            let links = Arc::clone(self);
            tokio::spawn(async move {
                links.hand_over_one(job, cancel_rx).await;
            });
        }
    }

    async fn hand_over_one(self: &Arc<Self>, mut job: Job, mut cancel_rx: watch::Receiver<bool>) {
        let job_id = job.id.clone();
        let _flight = Flight { links: Arc::clone(self), job_id: job_id.clone() };
        let work = job.work.clone();
        let Work::File { source } = &work else {
            return;
        };
        let hooks: Arc<dyn DirectHooks> = Arc::new(JobHooks {
            links: Arc::clone(self),
            job_id: job_id.clone(),
            cancel: cancel_rx.clone(),
        });
        // Pause and Remove end it wherever it is, also a script that waits for nothing.
        let answer = tokio::select! {
            biased;
            _ = cancelled(&mut cancel_rx) => None,
            answer = self.direct(source, job.password.as_deref(), Some(hooks)) => Some(answer),
        };
        let host = matches!(source, Source::Host { .. });
        let (direct, web) = match answer {
            Some(Ok(d)) => d,
            None => {
                self.edit(&job_id, |j| j.note.clear());
                return;
            }
            Some(Err(why)) => {
                self.edit(&job_id, |j| not_given(j, why, host));
                let _ = self.save();
                return;
            }
        };
        let answer = if host || job.unnamed {
            let answer = web.send(Req { headers: direct.headers.clone(), ..Req::get(&direct.url).file_headers() }).await;
            // DL-32: the engine would find no address either.
            if let (true, Err(_), Some(name)) = (host, &answer, web.unresolved()) {
                let why = NotGiven { message: "The file's server could not be reached".into(), retry: None, unresolved: Some(name) };
                self.edit(&job_id, |j| not_given(j, why, host));
                let _ = self.save();
                return;
            }
            answer.ok()
        } else {
            None
        };
        if host && answer.as_ref().is_some_and(|a| a.ok() && is_page(a)) && !job.name.to_ascii_lowercase().contains(".htm") {
            self.edit(&job_id, |j| {
                j.step = Step::Failed;
                j.note = "The site sent a page instead of the file".into();
            });
            let _ = self.save();
            return;
        }
        if job.unnamed {
            let wanted = direct
                .name
                .clone()
                .or_else(|| answer.as_ref().and_then(text::name_from_answer))
                .map(|n| text::safe_name(&n));
            if let Some(n) = wanted {
                let mut s = self.store();
                let mut taken = s
                    .jobs
                    .iter()
                    .filter(|j| j.id != job_id)
                    .map(|j| path_key(&j.dir, &j.name))
                    .collect();
                job.name = unique(&mut taken, &job.dir, &n);
                if let Some(j) = s.jobs.iter_mut().find(|j| j.id == job_id) {
                    j.name = job.name.clone();
                    j.unnamed = false;
                }
            }
        }
        let mut still = false;
        self.edit(&job_id, |j| {
            if !j.paused {
                j.step = Step::Adding;
                still = true;
            }
        });
        if !still {
            return;
        }
        if self.save().is_err() {
            self.edit(&job_id, |j| {
                j.step = Step::Waiting;
                j.after = now() + 30;
                j.note = "The service could not write its files".into();
            });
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
            if job.again {
                o.insert("header".into(), json!(existing_headers));
                o = with_own_options(job.options.clone(), o);
            } else {
                merge_plan_options(&mut o, &job.options, existing_headers, false);
            }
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
            Err(e) => self.edit(&job_id, |j| {
                j.step = Step::Failed;
                j.note = e;
            }),
        }
        let _ = self.save();
        let _ = self.rpc.save_session().await;
    }

    /// DL-16: a download whose link stopped working gets one new link and goes on with what it has.
    pub(super) async fn freshen(&self) {
        if self.store().downloads.values().all(Handed::settled) {
            return;
        }
        let Ok(stopped) = self.rpc.tell_stopped_all().await else { return };
        // A finished one needs no fresh link any more, and with none left the engine is not asked again.
        for d in stopped.iter().filter(|d| d["status"] == "complete") {
            if let Some(h) = self.store().downloads.get_mut(d["gid"].as_str().unwrap_or("")) { h.settle(); }
        }
        for d in stopped.iter().filter(|d| d["status"] == "error") {
            let gid = d["gid"].as_str().unwrap_or("");
            let had = done(d);
            let Some(h) = self.store().downloads.get(gid).filter(|h| !h.settled()).cloned() else { continue };
            if !h.may_refresh(had) {
                if let Some(h) = self.store().downloads.get_mut(gid) { h.settle(); }
                continue;
            }
            if !matches!(http_status(d["errorMessage"].as_str().unwrap_or("")), Some(401 | 403 | 404 | 410)) {
                continue;
            }
            let Some(path) = d["files"][0]["path"].as_str().map(PathBuf::from) else { continue };
            let (Some(dir), Some(name)) = (path.parent(), path.file_name().and_then(|n| n.to_str())) else { continue };
            // Its one try is used up before it is made: a crash cannot turn into a second one.
            if let Some(h) = self.store().downloads.get_mut(gid) { (h.refreshed, h.had) = (true, had); }
            if self.save().is_err() {
                continue;
            }
            if may_ask(&h.source) {
                let old_opts = self.rpc.get_option(gid).await.unwrap_or_default();
                let global_opts = self.rpc.get_global_option().await.unwrap_or_default();
                self.back_to_waiting(gid, h, had, dir, name, preserved_download_options(&old_opts, &global_opts)).await;
                continue;
            }
            let outcome = match self.direct(&h.source, h.password.as_deref(), None).await {
                Ok((direct, web)) => {
                    let old_opts = self.rpc.get_option(gid).await.unwrap_or_default();
                    let global_opts = self.rpc.get_global_option().await.unwrap_or_default();
                    let plain = old_opts.get("follow-torrent").and_then(Value::as_str) == Some("false");
                    let o = with_own_options(preserved_download_options(&old_opts, &global_opts), self.engine_options(dir, name, plain, &direct, &web, &h.source));
                    self.rpc.add_uri(&[direct.url.clone()], &o).await.map_err(|e| match e { CallError::Rejected(e) => plain_error(&e), CallError::Uncertain(_) => "the engine's answer was lost".into() })
                }
                Err(e) => Err(e.message),
            };
            match outcome {
                Ok(new) => {
                    let _ = self.rpc.remove_download_result(gid).await;
                    let note = if h.note.is_empty() { "Fresh link".into() } else { format!("{}, fresh link", h.note) };
                    self.programs.moved(gid, &new);
                    let mut s = self.store();
                    s.downloads.remove(gid);
                    s.downloads.insert(new, Handed { note, refreshed: true, had, ..h });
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

/// DL-34: so much more of the file, and the next address that ends may be replaced again. A site that gives an address every time and
/// next to nothing with it is not asked without end.
const ENOUGH: u64 = 8 << 20;

impl Store {
    /// DL-34: what failed at a site is tried once more when the site files are newer than those it failed with. How many that is.
    pub(super) fn newer_hosts(&mut self, revision: u64) -> usize {
        if revision <= self.hosts {
            return 0;
        }
        self.hosts = revision;
        let failed = self.jobs.iter_mut().filter(|j| j.step == Step::Failed && matches!(j.work, Work::File { source: Source::Host { .. } }));
        failed.map(Job::anew).count()
    }
}

impl Job {
    /// A failed one starts from the beginning.
    pub(super) fn anew(&mut self) {
        self.step = if self.remote.is_some() { Step::Fetching } else { Step::Waiting };
        (self.after, self.tries, self.since) = (0, 0, now());
        self.unresolved.clear();
        self.note.clear();
    }
}

impl Handed {
    /// DL-34: addresses rarely outlive a restart, so each start of the service may ask once more.
    pub(super) fn after_a_start(&mut self) {
        (self.refreshed, self.had) = (false, 0);
    }

    fn may_refresh(&self, done: u64) -> bool {
        !self.refreshed || done >= self.had.saturating_add(ENOUGH)
    }

    /// It is finished, or its new address brought nothing: only the user starts it again.
    fn settle(&mut self) {
        (self.refreshed, self.had) = (true, u64::MAX);
    }

    fn settled(&self) -> bool {
        self.refreshed && self.had == u64::MAX
    }
}

/// What the engine has of a download, in bytes.
fn done(d: &Value) -> u64 {
    d["completedLength"].as_str().and_then(|n| n.parse().ok()).unwrap_or(0)
}

fn may_ask(source: &Source) -> bool {
    matches!(source, Source::Host { host, .. } if host_by_id(host).is_some_and(|h| h.may_ask()))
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

    fn a_job() -> Job {
        Job { id: "job-1".into(), work: Work::File { source: Source::Host { host: "h".into(), page: "https://a.example/1".into() } }, name: "a".into(), size: 1, dir: "D:\\Out".into(), unnamed: false, plain: false, step: Step::Waiting, note: String::new(), paused: false, cached: false, remote: None, hash: String::new(), after: 0, tries: 0, since: 0, progress: 0.0, speed: 0, selected_paths: Vec::new(), options: Map::new(), start: String::new(), again: false, had: 0, unresolved: String::new(), password: None }
    }

    #[test]
    fn a_host_that_names_a_time_is_asked_again_without_end() {
        let mut j = a_job();
        for _ in 0..50 {
            not_given(&mut j, NotGiven { message: "One at a time".into(), retry: Some(300), unresolved: None }, true);
        }
        assert!(j.step == Step::Waiting && j.after >= now() + 290 && j.note == "One at a time");
        not_given(&mut j, NotGiven { message: "Gone".into(), retry: None, unresolved: Some("a.example".into()) }, true);
        assert!(j.step == Step::Failed && j.unresolved == "a.example");
        let mut j = a_job();
        for n in 1..=10 {
            not_given(&mut j, NotGiven { message: "Busy".into(), retry: Some(30), unresolved: None }, false);
            assert_eq!(j.step == Step::Failed, n == 10);
        }
    }

    #[tokio::test]
    async fn a_cancel_is_heard_and_a_lost_sender_is_none() {
        let (tx, mut rx) = watch::channel(false);
        let soon = Duration::from_millis(50);
        assert!(tokio::time::timeout(soon, cancelled(&mut rx)).await.is_err());
        tx.send(true).unwrap();
        assert!(tokio::time::timeout(soon, cancelled(&mut rx)).await.is_ok());
        let (tx, mut rx) = watch::channel(false);
        drop(tx);
        assert!(tokio::time::timeout(soon, cancelled(&mut rx)).await.is_err());
    }

    #[test]
    fn a_fresh_address_is_earned_by_progress_or_a_start() {
        let mut h = Handed { source: Source::TorBox { section: crate::torbox::Section::Webdl, id: 1, file: 2 }, note: String::new(), refreshed: false, had: 0, password: None };
        assert!(h.may_refresh(0));
        (h.refreshed, h.had) = (true, 100);
        assert!(!h.may_refresh(100) && !h.may_refresh(ENOUGH) && h.may_refresh(ENOUGH + 100) && !h.settled());
        h.settle();
        assert!(h.settled() && !h.may_refresh(u64::MAX - 1));
        h.after_a_start();
        assert!(h.may_refresh(0) && !h.settled());
        assert_eq!((done(&json!({ "completedLength": "42" })), done(&json!({}))), (42, 0));
    }

    #[test]
    fn newer_site_files_start_failed_downloads_once() {
        let failed = |id: &str| Job { id: id.into(), step: Step::Failed, note: "Wrong CAPTCHA".into(), tries: 1, ..a_job() };
        let torbox = Job { work: Work::File { source: Source::TorBox { section: crate::torbox::Section::Webdl, id: 1, file: 2 } }, ..failed("job-2") };
        let mut s = Store { jobs: vec![failed("job-1"), torbox, Job { paused: true, ..a_job() }], hosts: 14, ..Default::default() };
        assert_eq!(s.newer_hosts(16), 1);
        assert!(s.jobs[0].step == Step::Waiting && s.jobs[0].note.is_empty() && s.jobs[0].tries == 0 && s.jobs[1].step == Step::Failed && s.jobs[2].paused);
        s.jobs[0].step = Step::Failed;
        assert_eq!((s.newer_hosts(16), s.newer_hosts(15), s.hosts), (0, 0, 16));
    }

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
