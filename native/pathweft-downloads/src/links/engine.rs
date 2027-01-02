//! From a stored source to the engine: direct links are asked for, handed over, renewed when they stop working (DL-16) and
//! added once more when the user says so (DL-26).

use super::mirrors::{CAPTCHA, Mirror, WAIT, exact, folder_and_name, site_name, told};
use super::{Handed, Job, Links, PendingCaptcha, Source, Step, Store, Work, keys, now, options, path_key, plain_error};
use super::replacement::{Next, OUTPUT, SIZE};
use super::magnet_retry::is_magnet;
use super::torrent_files::FileId;
use super::retry::{self, OUT_OF_REACH, Way, way};
use crate::modules::byparr::http_status;
use crate::modules::preserved_download_options;
use crate::resolver::hosts::{CaptchaSpec, Direct, DirectHooks, Refusal};
use crate::resolver::web::{RealWeb, Req, Web};
use crate::resolver::{host_by_id, text};
use crate::rpc_client::CallError;
use async_trait::async_trait;
use base64::Engine;
use serde_json::{Map, Value, json};
use std::collections::{BTreeMap, HashMap, HashSet};
use std::path::Path;
use std::sync::Arc;
use std::time::Duration;
use tokio::sync::{oneshot, watch};
use url::Url;

/// A job's place in `Links::in_flight`, given back however its hand-over ends.
pub(super) struct Flight {
    links: Arc<Links>,
    job_id: String,
}

impl Flight {
    pub(super) fn of(links: &Arc<Links>, job_id: &str) -> Self {
        links.in_flight.lock().unwrap_or_else(|e| e.into_inner()).insert(job_id.into(), watch::channel(false).0);
        Self { links: Arc::clone(links), job_id: job_id.into() }
    }
}

impl Drop for Flight {
    fn drop(&mut self) {
        self.links.in_flight.lock().unwrap_or_else(|e| e.into_inner()).remove(&self.job_id);
        self.links.wake_all();
    }
}

struct JobHooks {
    links: Arc<Links>,
    job_id: String,
    cancel: watch::Receiver<bool>,
    /// Told when another address of the file goes first (DL-36).
    turned: watch::Sender<bool>,
}

impl JobHooks {
    /// The site wants this much before it gives the file: an address that wants less is asked instead.
    fn another_first(&self, rank: u8, wait: u64) -> bool {
        let mut another = false;
        self.links.edit(&self.job_id, |j| another = !j.paused && j.put_back(rank, wait));
        if another {
            let _ = self.links.save();
            let _ = self.turned.send(true);
        }
        another
    }
}

#[async_trait]
impl DirectHooks for JobHooks {
    async fn wait(&self, host_name: &str, seconds: u32, _why: Option<&str>) -> Result<(), Refusal> {
        if seconds > 0 && self.another_first(WAIT, u64::from(seconds)) {
            return Err(Refusal::Other("Another mirror goes first".into()));
        }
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
        if self.another_first(CAPTCHA, 0) {
            return Err(Refusal::Other("Another mirror goes first".into()));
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
            if *cancel.borrow() {
                return Err(Refusal::Other("Cancelled".into()));
            }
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
        // Its place is free while it waits for the user; the file needs a decision of its own afterwards (#465).
        self.links.places.lock().unwrap_or_else(|e| e.into_inner()).started.remove(&self.job_id);
        self.links.edit(&self.job_id, |j| j.note = "Answer the CAPTCHA".into());
        if let Some(event) = self.links.ask_event.get() {
            crate::win::signal_event(event);
        }

        // HOST-15: it waits as long as it takes; only the user ends it.
        let res = tokio::select! {
            ans = rx => match ans {
                Ok(Some(token)) => Ok(token),
                _ => Err(Refusal::Other("The CAPTCHA was not answered".into())),
            },
            _ = cancel.changed() => {
                Err(Refusal::Other("Cancelled".into()))
            }
        };
        self.links.captchas.lock().unwrap_or_else(|e| e.into_inner()).retain(|c| c.id != cap_id);
        self.links.edit(&self.job_id, |j| j.note.clear());
        res
    }
}

/// The site a file is asked from.
pub(super) fn site(job: &Job) -> Option<String> {
    let Work::File { source: Source::Host { page, .. } } = &job.work else { return None };
    Url::parse(page).ok()?.host_str().map(str::to_owned)
}

async fn cancelled(cancel: &mut watch::Receiver<bool>) {
    if cancel.wait_for(|c| *c).await.is_err() {
        std::future::pending::<()>().await; // nobody is left to cancel it
    }
}

/// Why a source gave no link: the text for the row, when to ask again, and the name that has no usable address (DL-32).
#[derive(Default)]
pub(super) struct NotGiven {
    pub(super) message: String,
    pub(super) retry: Option<u64>,
    pub(super) unresolved: Option<String>,
    /// The site gave no answer at all (DL-46).
    pub(super) out_of_reach: bool,
}

impl From<String> for NotGiven {
    fn from(message: String) -> Self {
        Self { message, ..Default::default() }
    }
}

/// The site told the size again with the link: another one than the file had when it was added is another file.
fn same_file(answer: (Direct, RealWeb, String), source: &Source, size: (u64, Option<text::SizePrecision>)) -> Result<(Direct, RealWeb, String), NotGiven> {
    match answer.0.size {
        Some(now) if size.0 > 0 && !text::same_size(size, (now, None)) => Err(format!("{}: The file has another size now", site_name(source)).into()),
        _ => Ok(answer),
    }
}

/// No link was given. A host or TorBox file-link endpoint can explicitly ask us to wait.
/// Preserve the ten-attempt limit for unanswered TorBox file-link requests.
fn not_given(j: &mut Job, mut why: NotGiven, host: bool) {
    let torbox = matches!(j.work, Work::File { source: Source::TorBox { .. } });
    if why.out_of_reach && !torbox {
        // DL-36: a name without an address ends a mirror for good.
        let ends = j.no_link >= OUT_OF_REACH || j.mirrors.several() && why.unresolved.is_some();
        why.retry = (!ends).then(|| retry::wait(j.busy));
        j.busy += 1;
        j.no_link += 1;
    } else {
        j.no_link = 0;
    }
    if j.mirrors.several() {
        return j.next_mirror(why);
    }
    let NotGiven { message, retry, unresolved, out_of_reach } = why;
    j.unresolved = unresolved.unwrap_or_default();
    if !(host || torbox && !out_of_reach) || retry.is_none() {
        j.tries += 1;
    }
    match retry {
        Some(s) if j.tries < 10 => {
            j.after = now() + s.max(5);
            j.note = message;
        }
        _ => j.fail(message),
    }
}

impl Links {
    /// DL-34: Resume, by the user on this one row. A failed download starts again with what it has of its file. Gives the id it has from now on.
    pub async fn resume(&self, id: &str) -> Result<String, String> {
        self.resume_row(id, true).await.map(|(id, _)| id)
    }

    /// `whole`: the user starts this row, also a torrent that waits for a choice of its files. For anybody else that one is left as it is: true.
    pub(super) async fn resume_row(&self, id: &str, whole: bool) -> Result<(String, bool), String> {
        const GONE: &str = "It is no longer in the list as it was; look at the list again";
        let _one = self.programs.one.lock().await;
        let file = FileId::parse(id);
        if let Some(reason) = self.automatic_torrent_hold(file.as_ref().map_or(id, |f| f.gid.as_str())) {
            if file.is_none() {
                let row = self.rpc.tell_status(id).await?;
                if self.resume_exact_metadata(id, &row).await? {
                    let _ = self.rpc.save_session().await;
                    return Ok((id.into(), false));
                }
                if reason == "Verifying selected torrent path" && row["status"] == "error" && !super::programs::is_described(&row) {
                    return self.try_again(id).await.map(|new| (new, false));
                }
            }
            return if whole { Err(reason) } else { Ok((id.into(), true)) };
        }
        if let Some(f) = file {
            let gid = self.pause_or_go_on(&f.gid, &[f.index], false).await?;
            return Ok((FileId { gid, ..f }.to_string(), false));
        }
        if id.starts_with("job-") {
            return if self.pause(Some(id), false)? > 0 { Ok((id.into(), false)) } else { Err(GONE.into()) };
        }
        let status = self.rpc.call_checked("aria2.tellStatus", vec![json!(id)]).await.map_err(|e| match e {
            CallError::Rejected(_) => GONE,
            CallError::Uncertain(_) => "The engine did not answer",
        })?;
        match status["status"].as_str() {
            Some("error") => return self.try_again(id).await.map(|id| (id, false)),
            // A page came in place of its file: the next address is asked anyway (#483).
            Some("complete") if self.store().page_instead(id, &status).is_some() => {
                self.wake_all();
                return Ok((id.into(), false));
            }
            Some("complete") => return Err("This download is complete".into()),
            Some("removed") => return Err(GONE.into()),
            Some("paused") if whole => {
                self.resume_its_files(id).await?;
                self.engine_does("aria2.unpause", id).await?
            }
            Some("paused") => {
                if self.resume_or_leave(id).await? {
                    return Ok((id.into(), true));
                }
            }
            _ => {}
        }
        let _ = self.rpc.save_session().await;
        Ok((id.into(), false))
    }

    /// DL-26: "Try again" on a failed download.
    pub(super) async fn try_again(&self, gid: &str) -> Result<String, String> {
        let _reservation = self.reserve_replacement(gid).ok_or("This download is being added again already")?;
        self.forget_damage(gid);
        self.add_again(gid).await
    }

    /// The options a new download starts from, as text.
    pub async fn global_options(&self) -> Result<HashMap<String, String>, String> {
        let all = self.rpc.get_global_option().await?;
        Ok(all.into_iter().filter_map(|(name, value)| Some((name, value.as_str()?.to_string()))).collect())
    }

    /// What was set for this download alone, for its next try. `d`: its row, as a failed one may have learned the size of its file.
    pub(super) async fn kept_options(&self, gid: &str, d: &Value) -> Result<Map<String, Value>, String> {
        let own = self.rpc.get_option(gid).await?;
        let mut options = super::in_memory::split(preserved_download_options(&own, &self.rpc.get_global_option().await?));
        self.believe(gid, d, &mut options);
        if self.programs.awaits_choice(gid) {
            options.insert("pause-metadata".into(), json!("true"));
        }
        Ok(options)
    }

    async fn direct(
        &self,
        source: &Source,
        size: u64,
        password: Option<&str>,
        hooks: Option<Arc<dyn DirectHooks>>,
    ) -> Result<(Direct, RealWeb, String), NotGiven> {
        let web = self.web();
        let account = match source { Source::Host { host, .. } => self.signed_in(host), _ => None };
        if let Some(why) = self.held_by_limit(source, account.as_ref()) {
            return Err(why);
        }
        let paid_checked = self.large_file_gate_before(source, size, account.as_ref()).await?;
        match source {
            Source::Host { host, page, key } => {
                let web = if account.is_some() { self.account_web() } else { web.public() }; // DL-13
                crate::resolver::ext::registry().refresh_if_changed();
                let h = host_by_id(host).ok_or_else(|| "This host is no longer supported".to_string())?;
                let url = Url::parse(page).map_err(|_| "The stored address is damaged".to_string())?;
                let name = h.name_at(&url);
                let direct = h.direct_keyed(&web, &url, key.as_ref(), account.as_ref(), password, hooks).await.map_err(|e| match e {
                    Refusal::Limit(secs, msg, user) => {
                        self.limit_met(source, user.as_deref().unwrap_or(""), u64::from(secs));
                        NotGiven { message: format!("{name}: {msg}"), retry: Some(u64::from(secs)), unresolved: web.unresolved(), out_of_reach: false }
                    }
                    Refusal::Retry(secs, msg) => {
                        NotGiven { message: format!("{name}: {msg}"), retry: Some(u64::from(secs)), unresolved: web.unresolved(), out_of_reach: false }
                    }
                    other => NotGiven { out_of_reach: no_answer(&other.to_string()), message: format!("{name}: {other}"), retry: None, unresolved: web.unresolved() },
                })?;
                self.large_file_gate_after(source, size, &direct, account.as_ref(), paid_checked).await?;
                web.refuse_private(&direct.url).await.map_err(|e| NotGiven { out_of_reach: no_answer(&e), message: format!("{name}: {e}"), retry: None, unresolved: web.unresolved() })?;
                let used = if direct.with_account { account.map(|s| s.user).unwrap_or_default() } else { String::new() };
                Ok((direct, web, used))
            }
            Source::Direct { url, referer, cookie } => {
                let headers = [("Referer", referer), ("Cookie", cookie)].into_iter().filter_map(|(n, v)| Some((n.to_string(), v.clone()?))).collect();
                Ok((Direct { url: url.clone(), headers, ..Default::default() }, web, String::new()))
            }
            Source::TorBox { section, id, file } => {
                let t = self.torbox_account().ok_or_else(|| "TorBox has no key in Settings".to_string())?;
                let url = t.link(*section, *id, *file).await.map_err(|e| NotGiven { retry: e.retry.or(e.unreachable.then_some(30)), message: e.message, out_of_reach: e.unreachable, ..Default::default() })?;
                Ok((Direct { url, ..Default::default() }, web, String::new()))
            }
        }
    }

    /// Without a name the engine takes the one the site's answer gives.
    fn engine_options(&self, dir: &Path, name: Option<&str>, plain: bool, direct: &Direct, web: &RealWeb, source: &Source) -> Map<String, Value> {
        let mut o = options(dir, plain);
        if let Some(name) = name {
            o.insert("out".into(), json!(name));
        }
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
            // HOST-13: some addresses work for one request only, so it is the download's own.
            if n == "1" {
                o.insert("use-head".into(), json!("false"));
            }
            o.insert("split".into(), json!(n));
        }
        if keys::of(source).is_some() {
            o.insert(keys::MARK.into(), json!("true"));
        }
        o
    }

    pub(super) async fn hand_over_one(self: &Arc<Self>, mut job: Job, mut cancel_rx: watch::Receiver<bool>) {
        let job_id = job.id.clone();
        let _flight = Flight { links: Arc::clone(self), job_id: job_id.clone() };
        if !self.store().can_hand_over(&job_id) {
            return;
        }
        let work = job.work.clone();
        let Work::File { source } = &work else {
            return;
        };
        if let Source::Direct { url, .. } = source && is_magnet(url) { return self.hand_over_magnet(&job, url).await; }
        let (turned, mut turned_rx) = watch::channel(false);
        let hooks: Arc<dyn DirectHooks> = Arc::new(JobHooks {
            links: Arc::clone(self),
            job_id: job_id.clone(),
            cancel: cancel_rx.clone(),
            turned,
        });
        // Pause and Remove end it wherever it is, also a script that waits for nothing.
        let asked = self.direct(source, job.size, job.password.as_deref(), Some(hooks));
        let answer = tokio::select! {
            biased;
            _ = cancelled(&mut cancel_rx) => None,
            _ = cancelled(&mut turned_rx) => return,
            answer = asked => Some(answer.and_then(|a| same_file(a, source, (job.size, job.size_precision)))),
        };
        // The site gave up in the same moment as it was put behind another mirror.
        if *turned_rx.borrow() {
            return;
        }
        let host = matches!(source, Source::Host { .. });
        let (direct, web, used_account) = match answer {
            Some(Ok(d)) => d,
            None => {
                self.edit(&job_id, |j| j.note.clear());
                return;
            }
            Some(Err(why)) => {
                if host {
                    tracing::info!("No link: {}", super::failure::for_the_log(&why.message, why.retry, &job.name));
                }
                self.edit(&job_id, |j| if !j.paused { not_given(j, why, host); });
                let _ = self.save();
                return;
            }
        };
        if job.unnamed {
            if let Some(n) = direct.name.as_deref().map(text::safe_name) {
                // DL-38: now its name is known, it may be a file that is in the list already.
                let there = self.everything().await.unwrap_or_default();
                let key = path_key(&job.dir, &n);
                let size = if job.size > 0 { Some((job.size, job.size_precision)) } else { direct.size.map(|size| (size, None)).or_else(|| exact(job.options.get(SIZE))) };
                let mine = Mirror::from_job(&job);
                let cancelled = *cancel_rx.borrow();
                if cancelled || self.join(&there, &key, size, mine, Some((&mut job, &n))).await.is_some() {
                    return;
                }
            }
        }
        // A site's own word for a size nobody knew: the engine then need not ask for it.
        if let Some(size) = direct.size.filter(|_| job.size == 0 && keys::of(source).is_some()) {
            job.size = size;
        }
        self.name_now(&mut job, source).await;
        job.account_user = used_account;
        let mut still = false;
        let gid = super::replacement::engine_id();
        self.edit(&job_id, |j| {
            if !j.paused {
                j.size = job.size;
                j.name.clone_from(&job.name);
                j.account_user.clone_from(&job.account_user);
                j.step = Step::Adding;
                j.gid.clone_from(&gid);
                still = true;
            }
        });
        if !still {
            return;
        }
        self.share_owned();
        let mut o = self.engine_options(&job.dir, (!job.unnamed).then_some(job.name.as_str()), job.plain, &direct, &web, source);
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
                o = with_own_options(job.options.clone(), o, source);
            } else {
                merge_plan_options(&mut o, &job.options, existing_headers, false);
            }
            keys::at_most(&mut o, &job.options, direct.connections);
        }
        if let Some((size, None)) = told((job.size, job.size_precision), source) {
            o.insert(SIZE.into(), json!(size.to_string()));
        }
        // One of a version that did not write this down yet has got somewhere under its name.
        if job.had > 0 && !job.unnamed && !o.contains_key(OUTPUT) {
            o.insert(OUTPUT.into(), json!(job.dir.join(&job.name)));
        }
        o.insert("gid".into(), json!(gid));
        job.single_use = o.get("use-head").and_then(Value::as_str) == Some("false");
        self.edit(&job_id, |j| j.single_use = job.single_use);
        if !self.give_stages(&job_id, &mut o).await || self.save().is_err() {
            self.edit(&job_id, |j| {
                j.not_added();
                j.after = now() + 30;
                j.note = "The service could not write its files".into();
            });
            return;
        }
        // Only the decision by speed that started this job starts its download (#465); without one it waits in the engine's queue.
        let starts = self.places.lock().unwrap_or_else(|e| e.into_inner()).started.remove(&job_id);
        let refused = match self.rpc.add_uri(&[direct.url.clone()], &o).await {
            Ok(_) => None,
            Err(CallError::Rejected(e)) => Some((plain_error(&e), true)),
            // The id tells whether it arrived.
            Err(CallError::Uncertain(_)) => match self.there(&gid, Duration::from_secs(super::replacement::LATE)).await {
                Some(_) => None,
                None => Some(("The engine's answer was lost; look at the list before trying again".into(), false)),
            },
        };
        match refused {
            None => {
                if job.start == "next" {
                    let _ = self.rpc.change_position(&gid, 0, "POS_SET").await;
                }
                self.settle(&job, &gid, Some(false), starts).await;
            }
            Some((e, refused)) => {
                self.edit(&job_id, |j| {
                    j.not_added();
                    if refused && j.mirrors.several() {
                        return j.next_mirror(format!("{}: {e}", site_name(source)).into());
                    }
                    j.fail(e);
                });
                self.share_owned();
            }
        }
        let _ = self.save();
        self.admit_wake.notify_one();
    }

    /// DL-16: a download whose link stopped working gets one new link and goes on with what it has.
    pub(super) async fn freshen(self: &Arc<Self>) {
        let Ok(stat) = self.rpc.get_global_stat().await else { return };
        let counts = ["numStopped", "numStoppedTotal"].map(|n| stat[n].as_str().unwrap_or("")).join(":");
        if !self.magnets.due() && self.store().downloads.values().all(Handed::settled) && *self.looked_at.lock().unwrap_or_else(|e| e.into_inner()) == counts {
            return;
        }
        const FOLLOW_KEYS: &[&str] = &["gid", "status", "errorCode", "errorMessage", "totalLength", "completedLength", "writtenFile", "infoHash", "pathweftFiles"];
        let Ok(stopped) = self.rpc.tell_stopped_all_keys(FOLLOW_KEYS).await else { return };
        let mut open = false;
        // A finished one needs no fresh link any more, and with none left the engine is not asked again.
        for d in stopped.iter().filter(|d| d["status"] == "complete") {
            let gid = d["gid"].as_str().unwrap_or("");
            let Some(_reservation) = self.reserve_replacement(gid) else { continue };
            let page = {
                let mut s = self.store();
                let Some(h) = s.downloads.get_mut(gid).filter(|h| !h.settled()) else { continue };
                let page = h.not_the_file(done(d));
                if !page { h.settle(); }
                page
            };
            if page {
                open |= self.next_address(d, NOT_THE_FILE).await;
            }
        }
        for d in stopped.iter().filter(|d| d["status"] == "error") {
            let gid = d["gid"].as_str().unwrap_or("");
            let Some(_reservation) = self.reserve_replacement(gid) else { open = true; continue };
            if !self.store().downloads.contains_key(gid) {
                open |= self.plain_again_later(d).await;
                continue;
            }
            if let Some(again) = self.damaged(gid, d).await {
                open |= again;
                continue;
            }
            let next = {
                let mut s = self.store();
                let Some(h) = s.downloads.get_mut(gid).filter(|h| !h.settled()) else { continue };
                let next = way(h, d);
                if next == Way::Over { h.settle(); }
                next
            };
            open |= match next {
                Way::Over => false,
                Way::Stays => { self.stays(gid); false }
                Way::Later(..) => self.again_later(d).await,
                Way::FromZero => self.again_with(d, 0, Next::RestartFromZero).await,
                Way::NextMirror => {
                    let message = d["errorMessage"].as_str().unwrap_or("");
                    let said = replacement_status(message).map_or_else(|| message.trim_start_matches("Recoverable error: ").to_string(), |s| format!("HTTP {s}"));
                    self.next_address(d, &said).await
                }
                Way::Refresh => self.refresh(d).await,
            };
        }
        if !open { self.magnets.looked(); }
        *self.looked_at.lock().unwrap_or_else(|e| e.into_inner()) = if open { String::new() } else { counts };
    }

    /// Back among the waiting ones for a fresh address. True when that has to be tried again.
    async fn again_with(&self, d: &Value, had: u64, next: Next) -> bool {
        let gid = d["gid"].as_str().unwrap_or("");
        let Some((dir, name)) = folder_and_name(d) else { return false };
        let Ok(options) = self.kept_options(gid, d).await else { return true };
        self.back_to_waiting(gid, had, &dir, &name, options, |_| next).await.map_err(|e| tracing::warn!("{e}")).is_err()
    }

    /// Its address ran out. A source that wants nothing from the user is asked at once. True when it has to be looked at again.
    pub(super) async fn refresh(&self, d: &Value) -> bool {
        let (gid, had) = (d["gid"].as_str().unwrap_or(""), done(d));
        let Some(h) = self.store().downloads.get(gid).cloned() else { return false };
        if may_ask(&h.source) || h.mirrors.several() {
            return self.again_with(d, had, Next::Refresh).await;
        }
        let Some((dir, name)) = folder_and_name(d) else { return false };
        let Ok(kept) = self.kept_options(gid, d).await else { return true };
        // As it is now: the failed try may have told another size.
        let Some(h) = self.store().downloads.get(gid).cloned() else { return false };
        let edit = |change: &dyn Fn(&mut Handed)| if let Some(h) = self.store().downloads.get_mut(gid) { change(h) };
        // Its one try is used up before it is made: a crash cannot turn into a second one.
        edit(&|h| (h.refreshed, h.had, h.renewing) = (true, had, true));
        if self.save().is_err() {
            edit(&|now| (now.refreshed, now.had, now.renewing) = (h.refreshed, h.had, false));
            return true;
        }
        let failed = match self.direct(&h.source, h.size, h.password.as_deref(), None).await.and_then(|a| same_file(a, &h.source, (h.size, h.size_precision))) {
            Ok((direct, web, used_account)) => {
                edit(&|h| h.account_user = used_account.clone());
                let plain = kept.get("follow-torrent").and_then(Value::as_str) == Some("false");
                let mut o = with_own_options(kept.clone(), self.engine_options(&dir, Some(&name), plain, &direct, &web, &h.source), &h.source);
                keys::at_most(&mut o, &kept, direct.connections);
                match self.move_in_engine(gid, d, &[direct.url.clone()], &o).await {
                    Ok(_) => return false,
                    Err(CallError::Rejected(e)) => plain_error(&e),
                    // `settle_moving` finds out whether it arrived.
                    Err(CallError::Uncertain(_)) => return true,
                }
            }
            // The site named a time: it goes on by itself then, with what is there, and its one try is not used up.
            Err(NotGiven { message, retry: Some(seconds), .. }) => {
                edit(&|now| (now.refreshed, now.had, now.renewing, now.note) = (h.refreshed, h.had, false, message.clone()));
                return self.again_with(d, had, Next::Later(seconds)).await;
            }
            Err(e) => e.message,
        };
        edit(&|h| {
            h.note = format!("No fresh link: {failed}");
            h.renewing = false;
        });
        let _ = self.save();
        true
    }

    /// DL-36: the address in use is done with; the next mirror goes on, or the row fails. True when that has to be tried again.
    async fn next_address(&self, d: &Value, said: &str) -> bool {
        let gid = d["gid"].as_str().unwrap_or("");
        let bad_page = d["status"] == "complete";
        let Some((dir, name)) = folder_and_name(d) else { return false };
        let Ok(options) = self.kept_options(gid, d).await else { return true };
        let ended = |h: &mut Handed| {
            let said = format!("{}: {said}", site_name(&h.source));
            h.mirrors.ended(said);
        };
        let last = {
            let mut s = self.store();
            let Some(h) = s.downloads.get_mut(gid) else { return false };
            let last = !bad_page && !h.mirrors.another_open();
            if last {
                ended(h);
                h.note = h.mirrors.words();
                h.settle();
            }
            last
        };
        if last {
            let _ = self.save();
            return false;
        }
        let next = |h: &mut Handed| {
            ended(h);
            let to = h.mirrors.next(now());
            if bad_page { Next::BadPage(to) } else { Next::Mirror(to.unwrap_or(0)) }
        };
        self.replace_row(gid, if bad_page { 0 } else { done(d) }, &dir, &name, options, bad_page.then_some(d), next).await.map_err(|e| tracing::warn!("{e}")).is_err()
    }

    pub(super) async fn forget_gone(&self) {
        let Ok(all) = self.everything().await else { return };
        let there: HashSet<&str> = all.iter().filter_map(|d| d["gid"].as_str()).collect();
        self.finished.forget_seen(&there);
        self.magnets.forget(&there);
        let before = self.store().downloads.len();
        {
            let mut s = self.store();
            // The old id of an open move owns both rows, also when only the new one is left (#499).
            let moving: HashSet<String> = s.in_moves().cloned().collect();
            // One that was handed over since the lists were read is in none of them.
            s.downloads.retain(|g, h| there.contains(g.as_str()) || moving.contains(g) || now().saturating_sub(h.at) < 60);
        }
        self.stays_failed.lock().unwrap_or_else(|e| e.into_inner()).retain(|g| there.contains(g.as_str()));
        if self.store().downloads.len() != before {
            self.share_owned();
            let _ = self.save();
        }
    }
}

/// What a mirror did that ended with a page.
pub(super) const NOT_THE_FILE: &str = "sent something else in place of the file";

/// DL-34: so much more of the file, and the next address that ends may be replaced again. A site that gives an address every time and
/// next to nothing with it is not asked without end.
const ENOUGH: u64 = 8 << 20;

impl Store {
    pub(super) fn can_hand_over(&self, id: &str) -> bool {
        self.jobs.iter().any(|j| j.id == id && j.step == Step::Waiting && !j.paused)
    }

    /// DL-34: what failed at a site is tried once more when the site files are newer than those it failed with. How many that is.
    pub(super) fn newer_hosts(&mut self, revision: u64) -> usize {
        if revision <= self.hosts {
            return 0;
        }
        self.hosts = revision;
        let failed = self.jobs.iter_mut().filter(|j| j.step == Step::Failed && (j.mirrors.at_a_site() || matches!(j.work, Work::File { source: Source::Host { .. } })));
        failed.map(Job::anew).count()
    }
}

impl Job {
    pub(super) fn replacement(id: String, h: Handed, had: u64, dir: &Path, name: &str, options: Map<String, Value>, mirror: Option<usize>) -> Self {
        let plain = options.get("follow-torrent").and_then(Value::as_str) == Some("false");
        let mut job = Job { id, work: Work::File { source: h.source }, name: name.into(), size: h.size, size_precision: h.size_precision, dir: dir.into(), unnamed: false, plain, step: Step::Waiting, gid: String::new(), failure_episode: String::new(), note: String::new(), paused: false, cached: false, remote: None, hash: String::new(), after: 0, tries: 0, missing_polls: 0, progress: 0.0, remote_sample: None, selected_paths: Vec::new(), options, start: String::new(), again: true, had, restart_416_used: h.restart_416_used, single_use: false, busy: h.busy, silent: h.silent, no_link: 0, unresolved: String::new(), mirrors: h.mirrors, turned: false, asked: None, damage: h.damage, account_user: h.account_user, password: h.password };
        if let Some(to) = mirror {
            job.go_to(to);
        }
        job
    }

    /// A failed one starts from the beginning.
    pub(super) fn anew(&mut self) {
        self.restart_416_used = false;
        self.damage = Default::default();
        self.failure_episode.clear();
        self.step = if self.remote.is_some() { Step::Fetching } else { Step::Waiting };
        (self.after, self.tries, self.busy, self.silent, self.no_link, self.missing_polls) = (0, 0, 0, 0, 0, 0);
        self.unresolved.clear();
        self.note.clear();
        if self.mirrors.several() {
            self.mirrors.restart();
            self.go_to(0);
        }
    }
}

impl Handed {
    /// DL-34: addresses rarely outlive a restart, so each start of the service may ask once more.
    pub(super) fn after_a_start(&mut self) {
        (self.refreshed, self.had, self.busy, self.silent) = (false, 0, 0, 0);
        self.mirrors.forget_tries();
    }

    pub(super) fn retry_after_416(&self, status: Option<u16>, done: u64) -> Option<bool> {
        (self.single_use && status == Some(416) && done == 0 && !matches!(self.source, Source::Direct { .. }))
            .then_some(!self.restart_416_used)
    }

    pub(super) fn may_refresh(&self, done: u64) -> bool {
        !self.refreshed || done >= self.had.saturating_add(ENOUGH)
    }

    /// It is finished, or its new address brought nothing: only the user starts it again.
    pub(super) fn settle(&mut self) {
        (self.refreshed, self.had) = (true, u64::MAX);
    }

    pub(super) fn settled(&self) -> bool {
        self.refreshed && self.had == u64::MAX
    }
}

/// The site's answer in the engine's words for a failure.
pub(super) fn replacement_status(message: &str) -> Option<u16> {
    http_status(message).or_else(|| {
        message.split_ascii_whitespace().zip(message.split_ascii_whitespace().skip(1))
            .any(|(protocol, code)| protocol.eq_ignore_ascii_case("http") && code.trim_end_matches([':', '.']) == "416")
            .then_some(416)
    })
}

/// What the engine has of a download, in bytes.
pub(super) fn done(d: &Value) -> u64 {
    d["completedLength"].as_str().and_then(|n| n.parse().ok()).unwrap_or(0)
}

/// The words of resolver/web.rs for a site that gave no answer.
fn no_answer(message: &str) -> bool {
    ["could not be reached", "did not answer in time", "connection to the site failed"].iter().any(|w| message.contains(w))
}

fn may_ask(source: &Source) -> bool {
    matches!(source, Source::Host { host, .. } if host_by_id(host).is_some_and(|h| h.may_ask()))
}

/// The lines of a `header` option.
pub(super) fn lines(v: Option<Value>) -> Vec<String> {
    match v {
        Some(Value::String(s)) => s.lines().map(str::to_string).collect(),
        Some(Value::Array(a)) => a.iter().filter_map(Value::as_str).map(str::to_string).collect(),
        _ => Vec::new(),
    }
}

/// A header a download was given, by its name in small letters.
pub(super) fn typed_header(options: &BTreeMap<String, Value>, name: &str) -> Option<String> {
    let given = lines(options.get("header").cloned());
    given.iter().find_map(|l| l.split_once(':').filter(|(n, _)| n.trim().eq_ignore_ascii_case(name)).map(|(_, v)| v.trim().to_string()))
}

/// A download's own options with what its source gives now on top. Headers typed for it stay; one the source gives again, and an
/// old cookie of a site that gives its own, do not.
fn with_own_options(mut own: Map<String, Value>, fresh: Map<String, Value>, source: &Source) -> Map<String, Value> {
    let name = |line: &str| line.split(':').next().unwrap_or("").trim().to_ascii_lowercase();
    own = super::in_memory::whole(own);
    // What comes from another site is not encrypted.
    own.remove(keys::MARK);
    let old = lines(own.remove("header"));
    own.extend(fresh);
    let mut headers = lines(own.remove("header"));
    let given: HashSet<String> = headers.iter().map(|h| name(h)).chain((!matches!(source, Source::Direct { .. })).then(|| "cookie".to_string())).collect();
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
        Job { id: "job-1".into(), work: Work::File { source: Source::Host { host: "h".into(), page: "https://a.example/1".into(), key: None } }, name: "a".into(), size: 1, size_precision: None, dir: "D:\\Out".into(), unnamed: false, plain: false, step: Step::Waiting, gid: String::new(), failure_episode: String::new(), note: String::new(), paused: false, cached: false, remote: None, hash: String::new(), after: 0, tries: 0, missing_polls: 0, progress: 0.0, remote_sample: None, selected_paths: Vec::new(), options: Map::new(), start: String::new(), again: false, had: 0, restart_416_used: false, single_use: false, busy: 0, silent: 0, no_link: 0, unresolved: String::new(), mirrors: Default::default(), turned: false, asked: None, damage: Default::default(), account_user: String::new(), password: None }
    }

    #[test]
    fn a_replacement_can_commit_only_once() {
        let mut store = Store::default();
        let old: Handed = serde_json::from_value(json!({ "source": { "kind": "direct", "url": "https://a.example/file" } })).unwrap();
        store.downloads.insert("old".into(), old);
        store.replace_handed("old", |_| a_job()).unwrap();
        assert!(store.replace_handed("old", |_| panic!("second replacement")).is_err());
        assert_eq!(store.jobs.len(), 1);
    }

    #[test]
    fn a_paused_or_removed_job_is_not_eligible_for_launch_or_join() {
        let mut store = Store::default();
        let snapshot = a_job();
        store.jobs.push(snapshot.clone());
        assert!(store.can_hand_over(&snapshot.id));
        store.jobs[0].paused = true;
        assert!(!store.can_hand_over(&snapshot.id));
        store.jobs.clear();
        assert!(!store.can_hand_over(&snapshot.id));
    }

    #[test]
    fn a_host_that_names_a_time_is_asked_again_without_end() {
        let mut j = a_job();
        for _ in 0..50 {
            not_given(&mut j, NotGiven { message: "One at a time".into(), retry: Some(300), ..Default::default() }, true);
        }
        assert!(j.step == Step::Waiting && j.after >= now() + 290 && j.note == "One at a time");
        not_given(&mut j, NotGiven { message: "Gone".into(), retry: None, unresolved: Some("a.example".into()), out_of_reach: false }, true);
        assert!(j.step == Step::Failed && j.unresolved == "a.example");
        let mut j = a_job();
        for n in 1..=10 {
            not_given(&mut j, NotGiven { message: "Busy".into(), retry: Some(30), ..Default::default() }, false);
            assert_eq!(j.step == Step::Failed, n == 10);
        }
    }

    #[test]
    fn unanswered_torbox_file_link_requests_still_end() {
        let mut j = a_job();
        j.work = Work::File { source: Source::TorBox { section: super::super::Section::Torrents, id: 21, file: 7 } };
        for n in 1..=10 {
            not_given(&mut j, NotGiven { message: "TorBox could not be reached".into(), retry: Some(30), out_of_reach: true, ..Default::default() }, false);
            assert_eq!(j.step == Step::Failed, n == 10);
        }
    }

    #[test]
    fn only_silence_ends_the_tries_of_a_plain_address() {
        let silent = || NotGiven { message: "could not be reached".into(), out_of_reach: true, ..Default::default() };
        let mut j = a_job();
        for _ in 0..OUT_OF_REACH {
            not_given(&mut j, silent(), true);
        }
        assert!(j.step == Step::Waiting && j.no_link == OUT_OF_REACH);
        // An answer, whatever it says, starts the count over.
        not_given(&mut j, NotGiven { message: "Busy".into(), retry: Some(30), ..Default::default() }, true);
        not_given(&mut j, silent(), true);
        assert!(j.step == Step::Waiting && j.no_link == 1);
        j.no_link = OUT_OF_REACH;
        not_given(&mut j, silent(), true);
        assert!(j.step == Step::Failed);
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
    fn single_use_416_gets_one_restart_even_after_the_normal_refresh() {
        let mut h: Handed = serde_json::from_value(json!({
            "source": { "kind": "host", "host": "example", "page": "https://a.example/file" },
            "refreshed": true, "had": 2048, "single_use": true
        })).unwrap();
        let status = replacement_status("Recoverable error: HTTP 416 Range Not Satisfiable");
        assert_eq!(status, Some(416));
        assert!(!h.may_refresh(0));
        assert_eq!(h.retry_after_416(status, 1), None);
        assert_eq!(h.retry_after_416(status, 0), Some(true));
        let replacement = super::super::replacement::job_for("job-new".into(), h.clone(), 0, Path::new("out"), "file.zip", Map::new(), Next::RestartFromZero);
        let restored: Job = serde_json::from_slice(&serde_json::to_vec(&replacement).unwrap()).unwrap();
        assert_eq!(restored.had, 0);
        h.restart_416_used = restored.restart_416_used;
        assert_eq!(h.retry_after_416(status, 0), Some(false));
        assert_eq!(h.retry_after_416(Some(200), 0), None);
    }

    #[test]
    fn a_fresh_address_is_earned_by_progress_or_a_start() {
        let mut h = Handed { source: Source::TorBox { section: crate::torbox::Section::Webdl, id: 1, file: 2 }, note: String::new(), refreshed: false, had: 0, restart_416_used: false, single_use: false, busy: 0, silent: 0, renewing: false, mirrors: Default::default(), key: String::new(), size: 0, size_precision: None, damage: Default::default(), account_user: String::new(), empty: false, at: 0, password: None };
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
        let host = Source::Host { host: "a".into(), page: "https://a.example/f".into(), key: None };
        let o = with_own_options(own.clone(), fresh, &host);
        assert_eq!(o["header"], json!(["Referer: b", "Cookie: new=1", "X-Mine: 1"]));
        // A plain link's cookie came from the user: nobody gives it again.
        let direct = Source::Direct { url: "https://a.example/f".into(), referer: None, cookie: None };
        assert_eq!(with_own_options(own, Map::new(), &direct)["header"], json!(["X-Mine: 1", "Cookie: old=1", "Referer: a"]));
        assert_eq!((o["max-download-limit"].as_str(), o["out"].as_str()), (Some("5"), Some("n")));
        // HOST-17: a mirror on another site is not encrypted, so the mark goes with the source that needed it.
        let marked = Map::from_iter([(keys::MARK.to_string(), json!("true"))]);
        assert!(!with_own_options(marked, Map::new(), &host).contains_key(keys::MARK));
    }
}
