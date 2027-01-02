//! Pathweft's own calls beside aria2's (docs/DOWNLOADS.md, the interface), on a second loopback port with the same secret and
//! envelope, and Click'n'Load's port (DL-17).

use crate::from_pages::FromPages;
use crate::links::{Go, Links, Order, Plan, Routes, Take, gone, separate, shown_name, texts};
use crate::resolver::containers::click_n_load;
use crate::resolver::web::Web;
use crate::resolver::{Request, Session, Sessions, opened};
use crate::settings::Settings;
use crate::testing::OVERRIDES;
use axum::extract::{DefaultBodyLimit, State};
use axum::http::{HeaderMap, StatusCode, header};
use axum::response::{IntoResponse, Response};
use axum::routing::{get, post};
use axum::{Json, Router};
use serde_json::{Map, Value, json};
use std::collections::{BTreeMap, HashMap};
use std::path::PathBuf;
use std::sync::{Arc, Mutex, RwLock};
use std::time::Duration;
use subtle_eq::same;
use tokio::sync::watch;
use tokio::task::JoinHandle;

const MAX_BODY: usize = 24 * 1024 * 1024;
const MAX_FILE: u64 = 16 * 1024 * 1024;
const MAX_WAITING: usize = 20;

fn torrent_select(p: &Value) -> Result<Option<crate::links::TorrentSelect>, String> {
    p.get("torrent_select").map(|v| {
        serde_json::from_value::<crate::links::TorrentSelect>(v.clone()).ok()
            .filter(|s| s.valid() && v.get("size").is_none_or(|s| s.as_u64().is_some()))
            .ok_or_else(|| "torrent_select requires an exact torrent-relative path and optional nonnegative byte size".into())
    }).transpose()
}

fn submission_selector(method: &str, p: &Value) -> Result<Option<crate::links::TorrentSelect>, String> {
    let exact = torrent_select(p)?;
    if (method == "pathweft.submissionAddExact") != exact.is_some() {
        return Err("An exact torrent selector requires pathweft.submissionAddExact and vice versa".into());
    }
    Ok(exact)
}

#[cfg(test)]
#[test]
fn exact_wire_requires_distinct_method_for_both_preview_and_write() {
    for check in [true, false] {
        let selector = json!({"check": check, "torrent_select": {"path": "a.bin", "size": 4}});
        assert!(submission_selector("pathweft.submissionAdd", &selector).is_err());
        assert!(submission_selector("pathweft.submissionAddExact", &selector).unwrap().is_some());
        let legacy = json!({"check": check});
        assert!(submission_selector("pathweft.submissionAdd", &legacy).unwrap().is_none());
        assert!(submission_selector("pathweft.submissionAddExact", &legacy).is_err());
    }
}

mod subtle_eq {
    /// Compares without stopping at the first difference.
    pub fn same(a: &str, b: &str) -> bool {
        a.len() == b.len() && a.bytes().zip(b.bytes()).fold(0, |d, (x, y)| d | (x ^ y)) == 0
    }
}

/// Live service state exposed through `pathweft.state` (S239).
#[derive(Debug, Clone, Default)]
pub struct ServiceState {
    pub restart: Vec<String>,
    pub refused: BTreeMap<String, String>,
    pub schedule_on: bool,
    pub schedule_until: Option<String>,
    pub proxy_warning: Option<String>,
}

pub struct Api {
    token: String,
    links: Arc<Links>,
    state: Arc<RwLock<ServiceState>>,
    sessions: Sessions,
    /// Resolves a web page asked for.
    pub(crate) from_pages: FromPages,
    /// Why Click'n'Load does not listen.
    problem: Mutex<Option<String>>,
    /// Click'n'Load is on (only_while_on).
    listening: std::sync::atomic::AtomicBool,
    /// Signalled when a web page sent links; Pathweft waits on it.
    event: String,
}

impl Api {
    pub fn new(secret: &str, links: Arc<Links>, state: Arc<RwLock<ServiceState>>, event: String) -> Arc<Self> {
        Arc::new(Self { token: format!("token:{secret}"), links, state, sessions: Sessions::default(), from_pages: FromPages::default(), problem: Mutex::default(), listening: Default::default(), event })
    }

    /// `sites`: TorBox's host list may be fetched; `lookup`: the account may be asked about submitted hashes.
    fn resolve(&self, mut request: Request, sites: bool, lookup: bool) -> Result<String, String> {
        request.sites = self.links.sites();
        request.secret = crate::resolver::source::secret(self.links.data_dir())?;
        let keep = if request.fresh { 0 } else { self.links.settings().mega.folder_minutes };
        let web = self.links.web().keeping(std::time::Duration::from_secs(60 * keep));
        let public: Arc<dyn Web> = Arc::new(web.public());
        let (scoped, links) = (Arc::clone(&self.links), Arc::clone(&self.links));
        let web: Arc<dyn Web> = if request.from_page { Arc::clone(&public) } else { Arc::new(web) };
        let keep = self.from_pages.kept_ids();
        self.sessions.start(web, public, request, &keep, async move { scoped.scope(sites).await }, move |hashes| async move { if lookup { links.cached(hashes).await } else { None } })
    }

    /// Submissions of other programs (docs/DOWNLOADS-PROGRAMS.md).
    async fn program(self: &Arc<Self>, method: &str, p: &Value) -> Result<Value, String> {
        let text = |name: &str| p[name].as_str().map(str::to_string).filter(|s| !s.trim().is_empty());
        match method {
            "pathweft.programFind" => self.links.program_find(&order(p, false)?).await,
            "pathweft.programAdd" => {
                let id = text("id").unwrap_or_default();
                let session = self.sessions.get(&id).filter(|s| s.done()).ok_or("This list is no longer kept; send the request again")?;
                let chosen = numbers(&p["links"]);
                let (links, order) = (session.take(&chosen).into_iter().map(|(_, f)| f).collect(), order(p, true)?);
                let torbox = p["torbox"] == true;
                let torbox_links = p["torbox_links"].as_array().map(|a| a.iter().filter_map(|n| n.as_u64().map(|n| n as usize)).collect());
                // In a task of its own: a caller that goes away must not leave it half added.
                let r = tokio::spawn(Arc::clone(&self.links).program_add(order, links, torbox, torbox_links)).await.map_err(|e| e.to_string())?;
                self.sessions.cancel(&id);
                r
            }
            "pathweft.submissionAdd" | "pathweft.submissionAddExact" => {
                let order = order(p, false)?;
                let exact = submission_selector(method, p)?;
                // PROG-03: a repeat is answered also when its list of links is long gone.
                let known = self.links.program_find_selected(&order, exact.as_ref()).await?;
                if known.as_object().is_some_and(|k| !k.is_empty()) {
                    return Ok(known);
                }
                // In a task of its own: a caller that goes away must not leave it half added.
                let (api, p) = (Arc::clone(self), p.clone());
                tokio::spawn(async move { api.submission(order, &p).await }).await.map_err(|e| e.to_string())?
            }
            "pathweft.programTake" => {
                let takes: Vec<(String, Vec<usize>)> = p["take"].as_array().into_iter().flatten().map(|t| (t["source"].as_str().unwrap_or("").to_string(), numbers(&t["files"]))).collect();
                self.links.program_take(&text("submission").ok_or("Missing submission")?, &takes).await
            }
            "pathweft.programDownloads" if p["submission"].is_null() => self.links.program_own(&text("program").unwrap_or_default()).await,
            "pathweft.programDownloads" => self.links.program_downloads(&text("submission").ok_or("Missing submission")?, &numbers(&p["files"])).await,
            "pathweft.programDeleted" => self.links.program_deleted(&text("submission").ok_or("Missing submission")?, &numbers(&p["files"]), p["kept"] != true).await,
            "pathweft.programStatus" => match text("submission").or_else(|| self.links.program_by_key(&text("program")?, &text("key")?)) {
                Some(id) => self.links.program_status(&id).await,
                None => Ok(json!({ "refused": "unknown_submission", "message": "Pathweft has no such submission." })),
            },
            _ => {
                self.links.program_change(&text("submission").ok_or("Missing submission")?, &text("action").unwrap_or_default(), &numbers(&p["files"])).await
            }
        }
    }

    /// One submission of a program with a list of links it has looked at; `check` only tells what would come of it. With `keep` the list stays
    /// for another one, until all of it is taken (MEGA-R4).
    async fn submission(&self, order: Order, p: &Value) -> Result<Value, String> {
        let expired = |message: &str| Ok(json!({ "refused": "session_expired", "message": message }));
        let id = p["id"].as_str().unwrap_or_default();
        let Some(session) = self.sessions.get(id).filter(|s| s.done()) else {
            return expired("This list of links is no longer kept; look at the links again.");
        };
        // One after the other: two must not take the same file, and a repeat waits for the first answer.
        let _turn = session.turn.lock().await;
        let exact = torrent_select(p)?;
        let known = self.links.program_find_selected(&order, exact.as_ref()).await?;
        if known.as_object().is_some_and(|k| !k.is_empty()) {
            return Ok(known);
        }
        if self.sessions.get(id).is_none() {
            return expired("This list of links is no longer kept; look at the links again.");
        }
        if p["check"] == true {
            return self.submission_add(order, &session, p).await;
        }
        let by = program(&order.name);
        if let Err(message) = self.from_pages.claim(id, &by) {
            return expired(&message);
        }
        let r = self.submission_add(order, &session, p).await;
        if r.as_ref().is_ok_and(|r| r.get("refused").is_none()) {
            session.took(p["take"].as_array().into_iter().flatten().filter_map(|t| t["source"].as_str()));
            if p["keep"] != true || session.all_taken() {
                self.sessions.cancel(id);
            }
        } else if session.untouched() {
            self.from_pages.give_back(id, &by);
        }
        r
    }

    async fn submission_add(&self, order: Order, session: &Session, p: &Value) -> Result<Value, String> {
        let text = |name: &str| p[name].as_str().map(str::to_string).filter(|s| !s.trim().is_empty());
        let (mut takes, mut whole) = (Vec::new(), Vec::new());
        for t in p["take"].as_array().into_iter().flatten() {
            let source = t["source"].as_str().unwrap_or("");
            let Some(found) = session.by_source(source) else {
                return Ok(json!({ "refused": "not_in_list", "message": "A link that was chosen is not in this list." }));
            };
            if session.has_taken(source) {
                return Ok(json!({ "refused": "taken_already", "message": format!("{} was taken from this list already.", shown_name(&found)) }));
            }
            takes.push(Take { source: source.into(), found, files: numbers(&t["files"]) });
            // Contract 2: all of its files only when the request named no links at all.
            whole.push(t["whole"] == true);
        }
        // Before a link to a torrent is fetched: nothing is asked for a submission that is refused anyway.
        if let Some(message) = takes.iter().find_map(|t| gone(&t.found)) {
            return Ok(json!({ "refused": "links_gone", "message": message }));
        }
        let (choose, torbox) = (p["choose_files"] == true, p["torbox"] == true);
        let torrent_select = torrent_select(p)?;
        if torrent_select.is_some() && (choose || takes.len() != 1
            || whole[0] || p["take"][0].get("files").is_some_and(|f| !f.as_array().is_some_and(Vec::is_empty))) {
            return Err("torrent_select requires one torrent without another selection".into());
        }
        let start_torrents = p["torrents"] == "start" || torrent_select.is_some();
        if start_torrents {
            if let Err(message) = self.open_lists(session, &mut takes, &whole).await {
                return Ok(json!({ "refused": "not_added", "message": message }));
            }
        }
        let options = p["options"].as_object().cloned().unwrap_or_default();
        if options.contains_key("out") && (takes.len() != 1 || !takes[0].files.is_empty()) {
            return Ok(json!({ "refused": "bad_option", "message": "A name can only be given to a single file." }));
        }
        if let Some((k, why)) = crate::options::check_options(&options, "download").into_iter().next() {
            return Ok(json!({ "refused": "bad_option", "message": format!("{k}: {why}") }));
        }
        let plan = Plan { dir: Some(order.folder.clone()).filter(|d| !d.as_os_str().is_empty()), choose, torrent_select, subfolders: p["subfolders"] == true, options, plain: !start_torrents, start: text("start").unwrap_or_else(|| "now".into()), ..Default::default() };
        let routes = Routes { upload: p["upload"] == true, torbox };
        let go = if p["check"] == true {
            Go::Look
        } else {
            let folders = p["folders"].as_array().map(|l| l.iter().filter_map(Value::as_str).map(PathBuf::from).collect());
            let torbox_sources = p["torbox_sources"].as_array().map(|l| l.iter().filter_map(Value::as_str).map(str::to_string).collect());
            Go::Add(folders, torbox_sources)
        };
        Arc::clone(&self.links).submission_add(order, takes, plan, routes, go).await
    }

    /// PROG-13: a link to a torrent or a link list that is to be started is fetched first, so that its files are known before any of it
    /// is added. `whole`: of which all of them are taken.
    async fn open_lists(&self, session: &Session, takes: &mut [Take], whole: &[bool]) -> Result<(), String> {
        for (t, whole) in takes.iter_mut().zip(whole).filter(|(t, _)| opened::starts_more(&t.found)) {
            t.found = match session.opened(&t.source) {
                Some(f) => f,
                None => {
                    let (engine, scope) = (self.links.global_options().await?, self.links.scope(false).await);
                    let f = opened::open(&self.links.web(), t.found.clone(), &engine, scope.torrents).await?;
                    session.keep_opened(&t.source, f.clone());
                    f
                }
            };
            if *whole {
                t.files = t.found.files.iter().map(|f| f.index).collect();
            }
        }
        Ok(())
    }

    async fn add_resolved(&self, p: &Value) -> Result<Value, String> {
        let text = |name: &str| p[name].as_str().map(str::to_string).filter(|s| !s.trim().is_empty());
        let flag = |name: &str| p[name] == true;
        let id = text("id").unwrap_or_default();
        self.from_pages.claim(&id, "window")?;
        let ready = (|| -> Result<_, String> {
            let session = self.sessions.get(&id).ok_or("This list is no longer kept; look again")?;
            if !session.done() {
                return Err("The links are still being checked".into());
            }
            let chosen: Vec<usize> = p["links"].as_array().into_iter().flatten().filter_map(|v| v.as_u64().map(|n| n as usize)).collect();
            let options: Map<String, Value> = p["options"].as_object().cloned().unwrap_or_default();
            let links = session.take(&chosen);
            if !options.is_empty() {
                if options.contains_key("out") && separate(&links) > 1 {
                    return Err("File name (out) can only be set for a single link".into());
                }
                let errs = crate::options::check_options(&options, "download");
                if let Some((k, msg)) = errs.into_iter().next() {
                    return Err(format!("{k}: {msg}"));
                }
            }
            let mut files: HashMap<usize, Vec<usize>> = HashMap::new();
            if let Some(obj) = p["files"].as_object() {
                for (k, v) in obj {
                    if let Ok(link_id) = k.parse::<usize>() {
                        let list: Vec<usize> = v.as_array().into_iter().flatten().filter_map(|n| n.as_u64().map(|x| x as usize)).filter(|&x| x > 0).collect();
                        if list.is_empty() {
                            return Err("Choose at least one file".into());
                        }
                        files.insert(link_id, list);
                    }
                }
            }
            let start = text("start").unwrap_or_else(|| "now".to_string());
            let plan = Plan { dir: text("dir").map(PathBuf::from), subfolders: flag("subfolders"), torbox: flag("torbox"), plain: flag("plain"), options, files, start, ..Default::default() };
            if plan.dir.as_ref().is_some_and(|d| !d.is_absolute()) {
                return Err("The folder must be a full path".into());
            }
            Ok((links, plan))
        })();
        let (links, plan) = match ready {
            Ok(ready) => ready,
            Err(e) => {
                self.from_pages.give_back(&id, "window");
                return Err(e);
            }
        };
        let a = self.links.add(links, plan).await;
        // The list has done its work; one with a link that failed stays for another try.
        if a.errors.is_empty() {
            self.sessions.cancel(&id);
        }
        Ok(json!({ "gids": a.gids, "jobs": a.jobs, "errors": a.errors.into_iter().map(|(link, error, uncertain)| json!({ "link": link, "error": error, "uncertain": uncertain })).collect::<Vec<_>>(), "accountTrouble": a.account_trouble, "torrents": torrents_told(&a.torrents) }))
    }

    pub(crate) async fn call(self: &Arc<Self>, method: &str, p: &Value) -> Result<Value, String> {
        let text = |name: &str| p[name].as_str().map(str::to_string).filter(|s| !s.trim().is_empty());
        let flag = |name: &str| p[name] == true;
        match method {
            "pathweft.resolve" => {
                let mut files = Vec::new();
                for f in p["files"].as_array().into_iter().flatten().filter_map(Value::as_str) {
                    let path = PathBuf::from(f);
                    let name = path.file_name().and_then(|n| n.to_str()).unwrap_or("file").to_string();
                    let size = tokio::fs::metadata(&path).await.map_err(|e| format!("{name}: {e}"))?.len();
                    if size > MAX_FILE {
                        return Err(format!("{name} is too large for a torrent or container file"));
                    }
                    files.push((name.clone(), tokio::fs::read(&path).await.map_err(|e| format!("{name}: {e}"))?));
                }
                let engine = if files.iter().any(|(name, _)| crate::resolver::is_metalink(name)) { self.links.global_options().await? } else { Default::default() };
                let request = Request { text: text("text").unwrap_or_default(), files, password: text("password"), engine, fresh: p["fresh"] == true, ..Default::default() };
                if request.text.is_empty() && request.files.is_empty() {
                    return Err("Nothing to look at".into());
                }
                let sites = p["torbox"] != false;
                let lookup = p["lookup"].as_bool().unwrap_or(sites);
                Ok(json!({ "id": self.resolve(request, sites, lookup)? }))
            }
            "pathweft.resolveStatus" => self.sessions.get(&text("id").unwrap_or_default()).map(|s| s.status()).ok_or_else(|| "This list is no longer kept; look again".into()),
            "pathweft.resolveCancel" => {
                let id = text("id").unwrap_or_default();
                // Contract 9: a request of a web page that waits is only decided by whoever answers it.
                // One that a program has begun to take is that program's (MEGA-R4).
                let waits = self.from_pages.waiting_ids().contains(&id);
                if waits || self.from_pages.taken_by_another(&id, &program(&text("program").unwrap_or_default())) {
                    return Ok(json!({ "cancelled": false, "waits": waits }));
                }
                Ok(json!({ "cancelled": self.sessions.cancel(&id), "waits": false }))
            }
            "pathweft.addResolved" => self.add_resolved(p).await,
            "pathweft.engineOptions" => Ok(crate::options::catalogue()),
            "pathweft.checkOptions" => {
                let options = p["options"].as_object().cloned().unwrap_or_default();
                let scope = text("scope").unwrap_or_else(|| "engine".to_string());
                Ok(json!({ "errors": crate::options::check_options(&options, &scope) }))
            }
            "pathweft.state" => {
                let st = self.state.read().map(|s| s.clone()).unwrap_or_default();
                let notes = self.links.paused_metadata_notes().await;
                let mut refused = st.refused;
                if let Some(warn) = st.proxy_warning {
                    refused.insert("proxy".to_string(), warn);
                }
                Ok(json!({
                    "restart": st.restart,
                    "refused": refused,
                    "schedule": { "on": st.schedule_on, "until": st.schedule_until },
                    "notes": notes,
                    "auto_torrent_selection": self.links.visible_automatic_torrent_holds().await,
                    "accounts": self.links.account_troubles(),
                }))
            }
            // CHO-2: several that were named, without the torrents whose files are still to be chosen.
            "pathweft.resume" if p["ids"].is_array() => {
                let ids: Vec<String> = p["ids"].as_array().into_iter().flatten().filter_map(|g| g.as_str().map(str::to_string)).collect();
                self.links.resume_many(&ids).await
            }
            "pathweft.resume" => match text("id") {
                Some(id) => {
                    // Job resume records this only once its hold has been checked.
                    if !id.starts_with("job-") { self.links.started_by_hand(&id); }
                    Ok(json!({ "id": self.links.resume(&id).await?, "errors": [] }))
                }
                None => {
                    let (errors, waiting, program_waiting) = self.links.resume_all_with_choices().await?;
                    Ok(json!({ "errors": errors, "waiting": waiting, "program_waiting": program_waiting }))
                }
            },
            "pathweft.startCandidate" => {
                let id = text("id").ok_or("Missing candidate ID")?;
                let choice = text("choice").ok_or("Missing candidate choice")?;
                self.links.start_candidate(&id, &choice).await?;
                Ok(json!({ "id": id }))
            }
            "pathweft.jobs" => {
                let ids = |name: &str| p[name].as_array().into_iter().flatten().filter_map(|g| g.as_str().map(str::to_string)).collect();
                let mut v = self.links.view(ids("failed"), ids("complete")).await?;
                v["clicknload"] = json!(self.problem.lock().unwrap_or_else(|e| e.into_inner()).clone());
                Ok(v)
            }
            "pathweft.finished" => Ok(self.links.finished(p["since"].as_u64().unwrap_or(0))),
            "pathweft.unresolved" => {
                let gids = p["gids"].as_array().into_iter().flatten().filter_map(|g| g.as_str().map(str::to_string)).collect();
                Ok(self.links.unresolved(gids).await)
            }
            "pathweft.jobRemove" => Ok(json!({ "removed": self.links.remove(&text("id").unwrap_or_default()) })),
            "pathweft.chooseFiles" => {
                let (id, files) = (text("id").ok_or("Missing id")?, numbers(&p["files"]));
                let expected_held = match &p["expectedHeld"] {
                    Value::Null => None,
                    Value::Bool(held) => Some(*held),
                    _ => return Err("expectedHeld must be a boolean".into()),
                };
                self.links.choose_files_if(&id, &files, flag("start"), expected_held).await?;
                Ok(json!({}))
            }
            "pathweft.jobPause" if flag("block") => Ok(json!({ "changed": self.links.stop_for_name(&text("id").unwrap_or_default())? })),
            "pathweft.jobPause" if p["id"].is_null() && flag("paused") => self.links.pause_all().await,
            "pathweft.jobPause" => Ok(json!({ "changed": self.links.pause(text("id").as_deref(), flag("paused"))? })),
            "pathweft.hold" => {
                let held = self.links.hold_choices(Some(&text("id").ok_or("Missing id")?)).await?;
                Ok(json!({ "held": held }))
            }
            "pathweft.jobOptions" => self.links.job_options(&text("id").unwrap_or_default(), p["options"].as_object()),
            "pathweft.forceStart" => {
                let gid = text("id").or_else(|| text("gid")).ok_or("Missing id")?;
                let (started, left) = self.links.force_start(&gid, flag("whole")).await?;
                Ok(json!({ "started": started, "left": left }))
            }
            "pathweft.programFind" | "pathweft.programAdd" | "pathweft.submissionAdd" | "pathweft.submissionAddExact" | "pathweft.programTake" | "pathweft.programDownloads" | "pathweft.programDeleted" | "pathweft.programStatus" | "pathweft.programChange" => self.program(method, p).await,
            "pathweft.captchas" => Ok(self.links.captchas()),
            "pathweft.captchaAnswer" => {
                let id = text("id").ok_or("Missing CAPTCHA id")?;
                let answer = p["answer"].as_str().unwrap_or("").to_string();
                Ok(json!({ "accepted": self.links.captcha_answer(&id, answer) }))
            }
            "pathweft.captchaCancel" => {
                let id = text("id").ok_or("Missing CAPTCHA id")?;
                Ok(json!({ "cancelled": self.links.captcha_cancel(&id) }))
            }
            "pathweft.hosts" => Ok(json!(crate::resolver::ext::registry().list_info())),
            "pathweft.updateHosts" => {
                let web = self.links.web();
                let base = crate::resolver::ext::update::HOSTS_UPDATE_BASE;
                let summary = crate::resolver::ext::update::update_hosts(&web, self.links.data_dir(), base).await?;
                crate::resolver::ext::registry().reload();
                Ok(json!({ "updated": summary.updated, "total": summary.total }))
            }
            "pathweft.torboxCheck" => Ok(match self.links.torbox_account() {
                None => json!({ "ok": false, "message": "No key saved" }),
                Some(t) => match t.account().await {
                    Ok(plan) => json!({ "ok": true, "message": plan }),
                    Err(e) => json!({ "ok": false, "message": e.message }),
                },
            }),
            "pathweft.siteCheck" => self.links.check_account(&text("site").ok_or("Missing site")?, text("code").as_deref()).await,
            "pathweft.siteForget" => {
                self.links.forget_account(&text("site").ok_or("Missing site")?).await?;
                Ok(json!({}))
            }
            "pathweft.torboxSites" => {
                let account = self.links.torbox_account().ok_or("No key saved")?;
                Ok(json!(self.links.torbox_sites(&account).await.map_err(|e| e.message)?))
            }
            _ => self.shared(method, p).await,
        }
    }

    /// What the page and other programs both ask for (links/shared.rs), and the requests of web pages.
    async fn shared(&self, method: &str, p: &Value) -> Result<Value, String> {
        let text = |name: &str| p[name].as_str().map(str::to_string).filter(|s| !s.trim().is_empty());
        match method {
            "pathweft.speeds" => Ok(self.links.speeds(&text("id").ok_or("Missing id")?)),
            "pathweft.unpackNotes" => {
                self.links.set_unpack_notes(texts(&p["notes"]));
                Ok(json!({}))
            }
            "pathweft.nameAllowed" => Ok(json!(self.links.name_allowed(&text("domain").ok_or("Missing domain")?, &texts(&p["downloads"]))?)),
            "pathweft.again" => {
                let a = self.links.again(&text("id").ok_or("Missing id")?).await?;
                let files = match &a.file {
                    Some(f) => vec![(f.file_name().and_then(|n| n.to_str()).unwrap_or("file.torrent").to_string(), tokio::fs::read(f).await.map_err(|e| e.to_string())?)],
                    None => Vec::new(),
                };
                let request = Request { text: a.text, files, password: a.password, ..Default::default() };
                let sites = p["torbox"] != false;
                let lookup = p["lookup"].as_bool().unwrap_or(sites);
                Ok(json!({ "id": self.resolve(request, sites, lookup)?, "folder": a.dir, "file": a.index }))
            }
            "pathweft.fileChange" => {
                let ids: Vec<String> = p["ids"].as_array().into_iter().flatten().filter_map(|i| i.as_str().map(str::to_string)).collect();
                self.links.file_change(&ids, &text("action").unwrap_or_default(), p["delete"] == true, &text("priority").unwrap_or_default()).await
            }
            "pathweft.pending" => Ok(self.from_pages.list()),
            "pathweft.drop" => {
                let ids: Vec<String> = p["ids"].as_array().into_iter().flatten().filter_map(|i| i.as_str().map(str::to_string)).collect();
                let gone = self.from_pages.drop_these(&ids);
                for id in &gone {
                    self.sessions.cancel(id);
                }
                Ok(json!({ "dropped": gone }))
            }
            _ => Err(UNKNOWN.into()),
        }
    }
}

/// What each torrent joined: `added` and `present` count from 1 and are left out while its files are not known.
fn torrents_told(all: &[crate::links::Joined]) -> Value {
    all.iter().map(|t| {
        let mut told = json!({ "gid": t.gid, "joined": t.joined });
        for (name, files) in [("added", &t.added), ("present", &t.present)] {
            if let Some(files) = files {
                told[name] = json!(files);
            }
        }
        told
    }).collect()
}

const UNKNOWN: &str = "Unknown method";

fn numbers(list: &Value) -> Vec<usize> {
    list.as_array().into_iter().flatten().filter_map(|n| n.as_u64().map(|n| n as usize)).collect()
}

/// Who has a list of links. By name: allowing a program gives it another id, and one that is not allowed has none.
fn program(name: &str) -> String {
    format!("program/{}", name.trim().to_lowercase())
}

/// Who submits what (docs/DOWNLOADS-PROGRAMS.md).
/// `folder`: it must name one; without it the download folder and its folders by type decide.
fn order(p: &Value, folder: bool) -> Result<Order, String> {
    let text = |name: &str| p[name].as_str().unwrap_or("").trim().to_string();
    let o = Order { program: text("program"), name: text("name"), key: text("key"), fingerprint: text("fingerprint"), folder: PathBuf::from(text("folder")) };
    if o.name.is_empty() || o.key.is_empty() || o.fingerprint.is_empty() || !o.folder.is_absolute() && (folder || !o.folder.as_os_str().is_empty()) {
        return Err("A submission needs a name, a key and a full folder path".into());
    }
    Ok(o)
}

async fn rpc(State(api): State<Arc<Api>>, headers: HeaderMap, body: axum::body::Bytes) -> Response {
    // A web page can post here without asking: only this envelope with the secret is answered, and never to a page.
    if headers.contains_key(header::ORIGIN) {
        return StatusCode::FORBIDDEN.into_response();
    }
    let Ok(v) = serde_json::from_slice::<Value>(&body) else { return StatusCode::BAD_REQUEST.into_response() };
    let fail = |code: i64, message: &str| (StatusCode::BAD_REQUEST, Json(json!({ "jsonrpc": "2.0", "id": v["id"], "error": { "code": code, "message": message } }))).into_response();
    if !v["params"][0].as_str().is_some_and(|t| same(t, &api.token)) {
        return fail(1, "Unauthorized");
    }
    match api.call(v["method"].as_str().unwrap_or(""), &v["params"][1]).await {
        Ok(result) => Json(json!({ "jsonrpc": "2.0", "id": v["id"], "result": result })).into_response(),
        Err(e) if e == UNKNOWN => fail(-32601, &e),
        Err(e) => fail(1, &e),
    }
}

/// Listens on a free loopback port and gives its number.
pub async fn serve(api: Arc<Api>, mut shutdown: watch::Receiver<bool>) -> Result<(u16, JoinHandle<()>), String> {
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.map_err(|e| format!("failed to open the resolver's port: {e}"))?;
    let port = listener.local_addr().map_err(|e| e.to_string())?.port();
    let app = Router::new().route("/jsonrpc", post(rpc)).layer(DefaultBodyLimit::max(MAX_BODY)).with_state(api);
    let task = tokio::spawn(async move {
        // Ends with the service; an open request is not waited for.
        tokio::select! {
            _ = async { axum::serve(listener, app).await } => {}
            _ = stopped(&mut shutdown) => {}
        }
    });
    Ok((port, task))
}

async fn stopped(shutdown: &mut watch::Receiver<bool>) {
    while !*shutdown.borrow_and_update() {
        if shutdown.changed().await.is_err() {
            return;
        }
    }
}

// --- Click'n'Load ---

fn page(text: &str, script: bool) -> Response {
    let kind = if script { "application/javascript" } else { "text/html" };
    ([(header::CONTENT_TYPE, kind), (header::ACCESS_CONTROL_ALLOW_ORIGIN, "*")], text.to_string()).into_response()
}

/// A request that came through a name other than this PC's was sent by DNS rebinding.
fn local(headers: &HeaderMap) -> bool {
    headers.get(header::HOST).and_then(|h| h.to_str().ok()).is_some_and(|h| matches!(h.split(':').next(), Some("127.0.0.1" | "localhost")))
}

fn fields(body: &[u8]) -> Vec<(String, String)> {
    url::form_urlencoded::parse(body).into_owned().collect()
}

async fn received(api: &Api, headers: &HeaderMap, body: &[u8], encrypted: bool) -> Response {
    if !local(headers) {
        return StatusCode::FORBIDDEN.into_response();
    }
    let form = fields(body);
    let field = |name: &str| form.iter().find(|(n, v)| n == name && !v.trim().is_empty()).map(|(_, v)| v.as_str());
    let text = if encrypted {
        match click_n_load(field("crypted").unwrap_or(""), field("jk").unwrap_or(""), field("k").unwrap_or("")) {
            Ok(l) => l.join("\n"),
            Err(e) => return page(&format!("failed {e}\r\n"), false),
        }
    } else {
        field("urls").unwrap_or("").to_string()
    };
    if crate::resolver::text::links_in_text(&text).is_empty() {
        return page("failed\r\n", false);
    }
    if api.from_pages.count() >= MAX_WAITING {
        return page("failed: too many requests are waiting in Pathweft\r\n", false);
    }
    let source = field("source").and_then(|s| url::Url::parse(s).ok()).and_then(|u| u.host_str().map(str::to_string));
    let package = field("package").map(str::to_string);
    let request = Request { text, package: package.clone(), from_page: true, ..Default::default() };
    match api.resolve(request, true, true) {
        Ok(id) => {
            api.from_pages.add(id, package.or(source));
            crate::win::signal_event(&api.event);
            page("success\r\n", false)
        }
        Err(e) => page(&format!("failed: {e}\r\n"), false),
    }
}

/// Browsers ask first before a public page may reach this PC.
async fn preflight() -> Response {
    let allow = [("Access-Control-Allow-Origin", "*"), ("Access-Control-Allow-Methods", "GET, POST, OPTIONS"), ("Access-Control-Allow-Headers", "*"), ("Access-Control-Allow-Private-Network", "true")];
    (StatusCode::NO_CONTENT, allow).into_response()
}

/// Closing the port leaves the connections browsers keep open: those get nothing more either.
async fn only_while_on(State(api): State<Arc<Api>>, req: axum::extract::Request, next: axum::middleware::Next) -> Response {
    if api.listening.load(std::sync::atomic::Ordering::Relaxed) { next.run(req).await } else { StatusCode::FORBIDDEN.into_response() }
}

fn click_n_load_routes(api: Arc<Api>) -> Router {
    async fn hello(headers: HeaderMap) -> Response {
        if local(&headers) { page("JDownloader\r\n", false) } else { StatusCode::FORBIDDEN.into_response() }
    }
    Router::new()
        .route("/", get(hello))
        .route("/flash", get(hello))
        .route("/flash/", get(hello))
        // The words pages look for before they show their button.
        .route("/jdcheck.js", get(async || page("jdownloader=true;\r\nvar version='Pathweft';\r\n", true)).options(preflight))
        .route("/crossdomain.xml", get(async || page("<?xml version=\"1.0\"?><cross-domain-policy><allow-access-from domain=\"*\" /></cross-domain-policy>", false)))
        .route("/flash/add", post(async |State(api): State<Arc<Api>>, h: HeaderMap, b: axum::body::Bytes| received(&api, &h, &b, false).await).options(preflight))
        .route("/flash/addcrypted2", post(async |State(api): State<Arc<Api>>, h: HeaderMap, b: axum::body::Bytes| received(&api, &h, &b, true).await).options(preflight))
        .layer(DefaultBodyLimit::max(4 * 1024 * 1024))
        .layer(axum::middleware::from_fn_with_state(Arc::clone(&api), only_while_on))
        .with_state(api)
}

/// Opens and closes Click'n'Load's port with its switch (DL-17).
pub async fn click_n_load_port(api: Arc<Api>, settings: Arc<RwLock<Settings>>, mut shutdown: watch::Receiver<bool>) {
    let mut open: Option<JoinHandle<()>> = None;
    loop {
        let on = settings.read().is_ok_and(|s| s.clicknload.enabled);
        api.listening.store(on, std::sync::atomic::Ordering::Relaxed);
        if on && open.is_none() {
            let problem = match tokio::net::TcpListener::bind(("127.0.0.1", OVERRIDES.click_n_load)).await {
                Ok(l) => {
                    let app = click_n_load_routes(Arc::clone(&api));
                    open = Some(tokio::spawn(async move { let _ = axum::serve(l, app).await; }));
                    None
                }
                Err(_) => Some(format!("Click'n'Load: port {} is in use, by JDownloader for example", OVERRIDES.click_n_load)),
            };
            *api.problem.lock().unwrap_or_else(|e| e.into_inner()) = problem;
        } else if !on {
            if let Some(t) = open.take() {
                t.abort();
            }
            *api.problem.lock().unwrap_or_else(|e| e.into_inner()) = None;
        }
        tokio::select! {
            _ = tokio::time::sleep(Duration::from_secs(2)) => {}
            _ = stopped(&mut shutdown) => {
                if let Some(t) = open.take() { t.abort(); }
                return;
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_this_pc_is_answered() {
        let with = |h: &str| HeaderMap::from_iter([(header::HOST, h.parse().unwrap())]);
        assert!(local(&with("127.0.0.1:9666")) && local(&with("localhost:9666")));
        assert!(!local(&with("evil.example:9666")) && !local(&HeaderMap::new()));
        assert!(same("abc", "abc") && !same("abc", "abd") && !same("abc", "ab"));
        assert_eq!(fields(b"urls=http%3A%2F%2Fa.example%2F1&package=My+set"), [("urls".to_string(), "http://a.example/1".to_string()), ("package".into(), "My set".into())]);
    }

    #[tokio::test]
    async fn refused_add_resolved_leaves_request_openable_and_accepted_removes_it() {
        let dir = std::env::temp_dir().join(format!("pathweft-srv-{}", hex::encode(rand::random::<[u8; 6]>())));
        std::fs::create_dir_all(&dir).unwrap();
        let _ = rustls::crypto::ring::default_provider().install_default();
        let rpc = crate::rpc_client::RpcClient::new(1, "s").unwrap();
        let clients = Arc::new(RwLock::new(crate::resolver::web::Clients::new(Default::default()).unwrap()));
        let settings = Arc::new(RwLock::new(Settings::default()));
        let links = Links::new(rpc, clients, settings, Default::default(), &dir, Default::default()).unwrap();
        let api = Api::new("s", links, Arc::new(RwLock::new(ServiceState::default())), String::new());
        let id = api.resolve(Request::default(), false, false).unwrap();
        while !api.sessions.get(&id).unwrap().done() {
            tokio::time::sleep(Duration::from_millis(5)).await;
        }
        api.from_pages.add(id.clone(), Some("Pkg".into()));
        // Refused before add (relative dir): given back, still waiting and openable by another caller.
        assert!(api.add_resolved(&json!({ "id": id, "dir": "relative" })).await.is_err());
        assert_eq!(api.from_pages.count(), 1);
        assert!(api.from_pages.claim(&id, "program/1").is_ok());
        api.from_pages.give_back(&id, "program/1");
        // Accepted add: taken off the waiting list and session removed.
        assert!(api.add_resolved(&json!({ "id": id, "links": [] })).await.is_ok());
        assert_eq!(api.from_pages.count(), 0);
        assert!(api.sessions.get(&id).is_none());
        let _ = std::fs::remove_dir_all(&dir);
    }
}
