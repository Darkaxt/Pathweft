//! Resolved links on their way to the engine (DL-13, DL-14, DL-16). A plain link is handed over at once. A file of a host or
//! of TorBox waits here as a job, because its direct link expires: the link is asked for when the engine has a free place.
//! One task owns the state in links.json; the service's other parts talk to it through `Links`.

use crate::modules::byparr::http_status;
use crate::modules::{OwnedGids, preserved_download_options, write_json_atomic};
use crate::resolver::hosts::Direct;
use crate::resolver::web::{Clients, RealWeb, Req, Web, is_page};
use crate::resolver::{Found, Kind, State, TorBoxScope, host_by_id, host_for, text};
use crate::rpc_client::{CallError, RpcClient};
use crate::settings::Settings;
use crate::testing::OVERRIDES;
use crate::torbox::{Entry, Section, TorBox, TorBoxError};
use base64::Engine;
use serde::{Deserialize, Serialize};
use serde_json::{Map, Value, json};
use std::collections::{BTreeMap, HashSet};
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, MutexGuard, RwLock};
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};
use tokio::sync::{Notify, watch};
use url::Url;

const TICK: Duration = Duration::from_secs(2);
const TORBOX_EVERY: Duration = Duration::from_secs(5);
const HOSTERS_KEPT: Duration = Duration::from_secs(6 * 3600);

/// Where a file's direct link comes from, now and when it has to be asked for again.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(tag = "kind", rename_all = "lowercase")]
pub enum Source {
    Host { host: String, page: String },
    TorBox { section: Section, id: u64, file: u64 },
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(tag = "kind", rename_all = "lowercase")]
enum Work {
    /// One file whose link is asked for when it is its turn.
    File { source: Source },
    /// Still to be fetched by TorBox.
    Magnet { link: String },
    Torrent { path: PathBuf },
    Link { link: String },
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
enum Step {
    /// To be sent to TorBox, or waiting for a place in the engine.
    #[default]
    Waiting,
    /// Being sent to TorBox: after a crash it may be there already.
    Sending,
    /// TorBox has it and is fetching it.
    Fetching,
    /// Being handed to the engine: after a crash it may be there already.
    Adding,
    Failed,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
struct Job {
    id: String,
    work: Work,
    name: String,
    #[serde(default)]
    size: u64,
    dir: PathBuf,
    /// The share did not say the name; the direct link's answer does.
    #[serde(default)]
    unnamed: bool,
    /// A linked .torrent or .metalink stays a file (DL-11).
    #[serde(default)]
    plain: bool,
    #[serde(default)]
    step: Step,
    #[serde(default)]
    note: String,
    #[serde(default)]
    paused: bool,
    #[serde(default)]
    cached: bool,
    #[serde(default)]
    remote: Option<u64>,
    #[serde(default)]
    hash: String,
    /// Not before this time (seconds since 1970).
    #[serde(default)]
    after: u64,
    #[serde(default)]
    tries: u32,
    #[serde(default)]
    since: u64,
    #[serde(skip)]
    progress: f64,
    #[serde(skip)]
    speed: u64,
    /// Selected file paths for a TorBox torrent job (DL-24, matched by path).
    #[serde(default)]
    selected_paths: Vec<String>,
    /// Per-download options (without passwords) carried to hand_over (DL-26).
    #[serde(default)]
    options: Map<String, Value>,
    /// Start mode ("now", "next", "paused") carried to hand_over (DL-25).
    #[serde(default)]
    start: String,
    /// Never written: after a restart the share asks for it again.
    #[serde(skip)]
    password: Option<String>,
}

/// A download in the engine that came from a Source.
#[derive(Debug, Clone, Serialize, Deserialize)]
struct Handed {
    source: Source,
    #[serde(default)]
    note: String,
    /// Its one fresh link has been used.
    #[serde(default)]
    refreshed: bool,
    #[serde(skip)]
    password: Option<String>,
}

#[derive(Default, Serialize, Deserialize)]
struct Store {
    #[serde(default)]
    jobs: Vec<Job>,
    #[serde(default)]
    downloads: BTreeMap<String, Handed>,
}

pub struct Links {
    rpc: RpcClient,
    clients: Arc<RwLock<Clients>>,
    settings: Arc<RwLock<Settings>>,
    dir: PathBuf,
    owned: OwnedGids,
    store: Mutex<Store>,
    /// TorBox's hosts and when they were asked for.
    hosters: Mutex<Option<(Instant, Vec<String>)>>,
    /// Magnet child GIDs that have already been started once (DL-24).
    started_gids: Mutex<HashSet<String>>,
    wake: Notify,
}

fn now() -> u64 {
    SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default().as_secs()
}

fn new_id() -> String {
    format!("job-{}", hex::encode(rand::random::<[u8; 6]>()))
}

/// What to do with the links the user chose.
#[derive(Debug, Clone, Default)]
pub struct Plan {
    pub dir: Option<PathBuf>,
    /// Each package into a folder of its name.
    pub subfolders: bool,
    pub torbox: bool,
    pub plain: bool,
    /// Per-download engine options validated with scope "download" (DL-26).
    pub options: Map<String, Value>,
    /// Selected 1-based file indices per link id (DL-24).
    pub files: std::collections::HashMap<usize, Vec<usize>>,
    /// "now", "next" or "paused" (DL-25, DL-26).
    pub start: String,
}

#[derive(Debug, Default)]
pub struct Added {
    pub gids: Vec<String>,
    pub jobs: Vec<String>,
    /// Link number, message, and whether it may have been added all the same.
    pub errors: Vec<(usize, String, bool)>,
}

impl Links {
    pub fn new(rpc: RpcClient, clients: Arc<RwLock<Clients>>, settings: Arc<RwLock<Settings>>, downloads_dir: &Path, owned: OwnedGids) -> Arc<Self> {
        let file = downloads_dir.join("links.json");
        let store = match std::fs::read(&file) {
            Ok(raw) => serde_json::from_slice(&raw).unwrap_or_else(|_| {
                // A damaged file is kept beside the new one.
                let _ = std::fs::rename(&file, file.with_extension("damaged.json"));
                tracing::warn!("links.json was damaged and is set aside");
                Store::default()
            }),
            Err(_) => Store::default(),
        };
        let links = Self { rpc, clients, settings, dir: downloads_dir.to_path_buf(), owned, store: Mutex::new(store), hosters: Mutex::default(), started_gids: Mutex::default(), wake: Notify::new() };
        links.share_owned();
        Arc::new(links)
    }

    fn store(&self) -> MutexGuard<'_, Store> {
        self.store.lock().unwrap_or_else(|e| e.into_inner())
    }

    fn settings(&self) -> Settings {
        self.settings.read().map(|s| s.clone()).unwrap_or_default()
    }

    fn share_owned(&self) {
        if let Ok(mut o) = self.owned.write() {
            *o = self.store().downloads.keys().cloned().collect();
        }
    }

    fn save(&self) -> Result<(), String> {
        let r = write_json_atomic(&self.dir.join("links.json"), &*self.store());
        if let Err(e) = &r {
            tracing::warn!("{e}");
        }
        r
    }

    fn edit(&self, id: &str, change: impl FnOnce(&mut Job)) {
        if let Some(j) = self.store().jobs.iter_mut().find(|j| j.id == id) {
            change(j);
        }
    }

    fn clients(&self) -> Clients {
        self.clients.read().map(|c| c.clone()).unwrap_or_else(|e| e.into_inner().clone())
    }

    pub fn web(&self) -> RealWeb {
        let s = self.settings();
        RealWeb::new(self.clients(), s.byparr.enabled.then_some(s.byparr.url))
    }

    /// The TorBox account, when it is on and has a key. Its own web: never through Byparr, which would see the key.
    fn torbox(&self) -> Option<TorBox> {
        self.settings().torbox.enabled.then(|| self.torbox_account()).flatten()
    }

    pub fn torbox_account(&self) -> Option<TorBox> {
        let key = crate::win::read_credential(&OVERRIDES.credential).filter(|k| !k.trim().is_empty())?;
        Some(TorBox::new(Arc::new(RealWeb::new(self.clients(), None)), key))
    }

    pub fn sites(&self) -> Vec<crate::settings::SiteSignIn> {
        self.settings().sites
    }

    /// DL-24: paused magnet child torrents waiting for file selection when `pause-metadata` is on.
    /// Only shown until the download has been started once.
    pub async fn paused_metadata_notes(&self) -> BTreeMap<String, String> {
        let mut notes = BTreeMap::new();
        let pause_meta = self
            .settings()
            .engine
            .get("pause-metadata")
            .is_some_and(|v| v.eq_ignore_ascii_case("true"));
        if !pause_meta {
            return notes;
        }
        if let Ok(active) = self.rpc.tell_active().await {
            let mut started = self.started_gids.lock().unwrap_or_else(|e| e.into_inner());
            for item in active {
                if let Some(gid) = item.get("gid").and_then(Value::as_str) {
                    started.insert(gid.to_string());
                }
            }
        }
        let Ok(waiting) = self.rpc.tell_waiting_all().await else {
            return notes;
        };
        let mut started = self.started_gids.lock().unwrap_or_else(|e| e.into_inner());
        for item in &waiting {
            if item["status"] == "waiting" {
                if let Some(gid) = item.get("gid").and_then(Value::as_str) {
                    started.insert(gid.to_string());
                }
            }
        }
        for item in waiting {
            if item["status"] == "paused"
                && item.get("following").and_then(Value::as_str).is_some_and(|s| !s.is_empty())
            {
                if let Some(gid) = item.get("gid").and_then(Value::as_str) {
                    if !started.contains(gid) {
                        notes.insert(gid.to_string(), "Choose files".to_string());
                    }
                }
            }
        }
        notes
    }

    /// What TorBox can take now; its host list is asked for every six hours.
    pub async fn scope(&self) -> TorBoxScope {
        let s = self.settings().torbox;
        let Some(account) = self.torbox() else { return TorBoxScope::default() };
        let mut scope = TorBoxScope { torrents: s.torrents(), ..Default::default() };
        if s.hosters() {
            let kept = self.hosters.lock().unwrap_or_else(|e| e.into_inner()).as_ref().filter(|(t, _)| t.elapsed() < HOSTERS_KEPT).map(|(_, d)| d.clone());
            scope.domains = match kept {
                Some(d) => d,
                None => match account.hosters().await {
                    Ok(d) => {
                        *self.hosters.lock().unwrap_or_else(|e| e.into_inner()) = Some((Instant::now(), d.clone()));
                        d
                    }
                    Err(e) => {
                        tracing::warn!("TorBox's host list: {}", e.message);
                        Vec::new()
                    }
                },
            };
        }
        scope
    }

    pub async fn cached(&self, hashes: Vec<String>) -> HashSet<String> {
        match self.torbox() {
            Some(t) => t.cached(&hashes).await.unwrap_or_default(),
            None => HashSet::new(),
        }
    }

    // --- adding ---

    pub async fn add(&self, links: Vec<(usize, Option<Found>)>, plan: Plan) -> Added {
        let settings = self.settings();
        let mut out = Added::default();
        let mut taken: HashSet<String> = self.store().jobs.iter().map(|j| path_key(&j.dir, &j.name)).collect();
        let mut jobs = Vec::new();
        let single_link = links.len() == 1;
        let mut next_pos: i64 = 0;
        for (index, found) in links {
            let Some(f) = found else {
                out.errors.push((index, "This link is no longer in the list".into(), false));
                continue;
            };
            let known = f.name.as_deref().map(text::safe_name);
            let is_torrent_or_magnet = matches!(f.kind, Kind::Magnet | Kind::Torrent(_));
            // DL-28: empty dir uses the download folder with folders-by-type rules.
            let mut dir = match &plan.dir {
                Some(explicit) => explicit.clone(),
                None => crate::folders::resolve_dir(
                    Path::new(&settings.dir),
                    &settings.folders,
                    known.as_deref(),
                    is_torrent_or_magnet,
                ),
            };
            if let Some(p) = f.package.as_deref().filter(|_| plan.subfolders) {
                dir.push(text::safe_name(p));
            }
            dir.extend(f.folder.iter().map(|p| text::safe_name(p)));
            let through_torbox = plan.torbox && f.torbox || f.kind == Kind::TorBoxOnly;
            let mut name = |wanted: &str| unique(&mut taken, &dir, wanted);
            let selected_files = plan.files.get(&index).cloned().unwrap_or_default();
            let selected_paths: Vec<String> = selected_files
                .iter()
                .filter_map(|idx| f.files.iter().find(|lf| lf.index == *idx).map(|lf| lf.path.clone()))
                .collect();
            let work = match (&f.kind, through_torbox) {
                (Kind::Magnet, true) => Work::Magnet { link: f.url.clone() },
                (Kind::Torrent(bytes), true) => {
                    let path = self.dir.join(format!("torbox-{}.torrent", hex::encode(rand::random::<[u8; 6]>())));
                    if let Err(e) = std::fs::write(&path, bytes) {
                        out.errors.push((index, format!("The torrent file could not be kept: {e}"), false));
                        continue;
                    }
                    Work::Torrent { path }
                }
                (Kind::Host(_) | Kind::TorBoxOnly, true) => Work::Link { link: f.url.clone() },
                (Kind::Host(host), false) => Work::File { source: Source::Host { host: host.to_string(), page: f.url.clone() } },
                _ => {
                    let mut o = options(&dir, plan.plain);
                    if plan.start == "paused" {
                        o.insert("pause".into(), json!("true"));
                    }
                    if !selected_files.is_empty() {
                        let sel = selected_files.iter().map(usize::to_string).collect::<Vec<_>>().join(",");
                        o.insert("select-file".into(), json!(sel));
                    }
                    let mut resolver_headers = Vec::new();
                    if matches!(f.kind, Kind::Direct) {
                        if let Some(n) = known.as_deref().filter(|_| f.state == State::Online) {
                            o.insert("out".into(), json!(name(n)));
                        }
                        resolver_headers.extend(f.referer.as_ref().map(|r| format!("Referer: {r}")));
                        resolver_headers.extend(f.cookie.as_ref().map(|c| format!("Cookie: {c}")));
                    }
                    merge_plan_options(&mut o, &plan.options, resolver_headers, single_link);
                    let added = match &f.kind {
                        Kind::Torrent(b) | Kind::Metalink(b) => self.rpc.add_file(matches!(f.kind, Kind::Metalink(_)), base64::engine::general_purpose::STANDARD.encode(b), &o).await,
                        Kind::Magnet => self.rpc.add_uri(&[f.url.clone()], &o).await,
                        _ => self.rpc.add_uri(&[f.url.clone()], &o).await,
                    };
                    match added {
                        Ok(gid) => {
                            if plan.start == "next" {
                                let _ = self.rpc.change_position(&gid, next_pos, "POS_SET").await;
                                next_pos += 1;
                            }
                            out.gids.push(gid);
                        }
                        Err(CallError::Rejected(e)) => out.errors.push((index, plain_error(&e), false)),
                        Err(CallError::Uncertain(_)) => out.errors.push((index, "The engine's answer was lost; look at the list before adding it again".into(), true)),
                    }
                    continue;
                }
            };
            // A share that could not be listed gave only its address, not a file's name.
            let custom_out = if single_link {
                plan.options.get("out").and_then(Value::as_str).map(text::safe_name).filter(|s| !s.is_empty())
            } else {
                None
            };
            let unnamed = custom_out.is_none() && (known.is_none() || f.state != State::Online);
            let shown = custom_out.or(known).unwrap_or_else(|| "download".into());
            let shown = if matches!(work, Work::File { .. }) { name(&shown) } else { shown };
            let job_opts: Map<String, Value> = plan
                .options
                .iter()
                .filter(|(k, _)| !k.ends_with("-passwd") && *k != "out")
                .map(|(k, v)| (k.clone(), v.clone()))
                .collect();
            jobs.push(Job { id: new_id(), work, name: shown, size: f.size.unwrap_or(0), dir, unnamed, plain: plan.plain, step: Step::Waiting, note: String::new(), paused: plan.start == "paused", cached: f.cached, remote: None, hash: String::new(), after: 0, tries: 0, since: now(), progress: 0.0, speed: 0, selected_paths, options: job_opts, start: plan.start.clone(), password: f.password.clone() });
        }
        if !jobs.is_empty() {
            // What TorBox has already comes first (DL-14).
            jobs.sort_by_key(|j| !j.cached);
            out.jobs = jobs.iter().map(|j| j.id.clone()).collect();
            self.store().jobs.extend(jobs);
            let _ = self.save();
            self.wake.notify_one();
        }
        if !out.gids.is_empty() {
            let _ = self.rpc.save_session().await;
        }
        out
    }

    // --- the list ---

    /// The jobs as rows, and the notes of the downloads that came from them.
    pub fn view(&self) -> Value {
        let s = self.store();
        let jobs: Vec<Value> = s.jobs.iter().map(|j| {
            let torbox = !matches!(j.work, Work::File { source: Source::Host { .. } });
            json!({
                "id": j.id, "name": j.name, "size": j.size, "dir": j.dir, "torbox": torbox,
                "done": (j.progress * j.size as f64) as u64, "speed": j.speed,
                "state": if j.step == Step::Failed { "failed" } else if j.paused { "paused" } else if j.step == Step::Fetching { "fetching" } else { "waiting" },
                "note": j.note,
            })
        }).collect();
        let notes: Map<String, Value> = s.downloads.iter().filter(|(_, d)| !d.note.is_empty()).map(|(g, d)| (g.clone(), json!(d.note))).collect();
        json!({ "jobs": jobs, "notes": notes })
    }

    /// DL-26: "Try again" on a failed download (`pathweft.again`).
    pub async fn try_again(&self, gid: &str) -> Result<String, String> {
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
            let mut o = preserved_download_options(&old_opts, &global_opts);
            o.remove("header");
            let fresh = self.engine_options(dir, name, plain, &direct, &web, &h.source);
            for (k, v) in fresh {
                o.insert(k, v);
            }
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

    /// Takes the job off the list. What TorBox already has stays in the account.
    pub fn remove(&self, id: &str) -> bool {
        let gone = {
            let mut s = self.store();
            // Being handed over this moment: it is about to be an ordinary download.
            s.jobs.iter().position(|j| j.id == id && j.step != Step::Adding).map(|i| s.jobs.remove(i))
        };
        if let Some(Job { work: Work::Torrent { path }, .. }) = &gone {
            let _ = std::fs::remove_file(path);
        }
        if gone.is_some() {
            let _ = self.save();
        }
        gone.is_some()
    }

    /// Pause, resume, or try a failed one again; None for every job.
    pub fn pause(&self, id: Option<&str>, paused: bool) -> usize {
        let mut changed = 0;
        for j in self.store().jobs.iter_mut().filter(|j| id.is_none_or(|i| i == j.id)) {
            // "Resume all" leaves failed ones alone; resuming one of them tries it again.
            if j.step == Step::Failed && (paused || id.is_none()) {
                continue;
            }
            j.paused = paused;
            if !paused {
                j.after = 0;
                j.tries = 0;
                if j.step == Step::Failed {
                    j.step = if j.remote.is_some() { Step::Fetching } else { Step::Waiting };
                    j.since = now();
                    j.note.clear();
                }
            }
            changed += 1;
        }
        if changed > 0 {
            let _ = self.save();
            self.wake.notify_one();
        }
        changed
    }

    // --- the task ---

    pub async fn run(self: Arc<Self>, mut shutdown: watch::Receiver<bool>) {
        self.after_restart().await;
        let mut torbox_at = Instant::now() - TORBOX_EVERY;
        let mut pruned = Instant::now();
        loop {
            tokio::select! {
                _ = shutdown.changed() => if *shutdown.borrow() { return },
                _ = tokio::time::sleep(TICK) => {}
                _ = self.wake.notified() => {}
            }
            let round = async {
                self.freshen().await;
                self.send_to_torbox().await;
                if torbox_at.elapsed() >= TORBOX_EVERY {
                    self.ask_torbox().await;
                    torbox_at = Instant::now();
                }
                self.hand_over().await;
                if pruned.elapsed() >= Duration::from_secs(600) {
                    self.forget_gone().await;
                    pruned = Instant::now();
                }
            };
            // A slow site must not hold up the service's stop.
            tokio::select! {
                _ = round => {}
                _ = async { while !*shutdown.borrow_and_update() { if shutdown.changed().await.is_err() { break } } } => return,
            }
        }
    }

    /// Hand-overs and sends the last run did not finish.
    async fn after_restart(&self) {
        let open: Vec<Job> = self.store().jobs.iter().filter(|j| matches!(j.step, Step::Adding | Step::Sending)).cloned().collect();
        for j in open {
            if j.step == Step::Adding {
                match self.find_download(&j.dir, &j.name).await {
                    Ok(Some(gid)) => self.handed(&j, gid),
                    _ => self.edit(&j.id, |j| j.step = Step::Waiting),
                }
            }
            // Sending: send_to_torbox looks for it in the account first.
        }
        let _ = self.save();
    }

    async fn everything(&self) -> Result<Vec<Value>, String> {
        let mut all = self.rpc.tell_active().await?;
        all.extend(self.rpc.tell_waiting_all().await?);
        all.extend(self.rpc.tell_stopped_all().await?);
        Ok(all)
    }

    async fn find_download(&self, dir: &Path, name: &str) -> Result<Option<String>, String> {
        let wanted = path_key(dir, name);
        Ok(self.everything().await?.iter().find(|d| d["files"][0]["path"].as_str().is_some_and(|p| key_of(p) == wanted)).and_then(|d| d["gid"].as_str().map(str::to_string)))
    }

    fn handed(&self, job: &Job, gid: String) {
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
    async fn hand_over(&self) {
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
    async fn freshen(&self) {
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
                    let mut o = preserved_download_options(&old_opts, &global_opts);
                    o.remove("header");
                    let fresh = self.engine_options(dir, name, plain, &direct, &web, &h.source);
                    for (k, v) in fresh {
                        o.insert(k, v);
                    }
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

    async fn forget_gone(&self) {
        let Ok(all) = self.everything().await else { return };
        let there: HashSet<&str> = all.iter().filter_map(|d| d["gid"].as_str()).collect();
        let before = self.store().downloads.len();
        self.store().downloads.retain(|g, _| there.contains(g.as_str()));
        if self.store().downloads.len() != before {
            self.share_owned();
            let _ = self.save();
        }
    }

    // --- TorBox ---

    async fn send_to_torbox(&self) {
        let open = |j: &&Job| !matches!(j.work, Work::File { .. }) && matches!(j.step, Step::Waiting | Step::Sending) && !j.paused && j.after <= now();
        for _ in 0..5 {
            let Some(job) = self.store().jobs.iter().find(open).cloned() else { return };
            let Some(account) = self.torbox() else {
                self.edit(&job.id, |j| { j.after = now() + 10; j.note = "Waiting: TorBox is off or has no key".into(); });
                continue;
            };
            match self.send_one(&account, &job).await {
                Ok(c) => {
                    self.edit(&job.id, |j| {
                        j.step = Step::Fetching;
                        j.remote = c.0;
                        j.hash = c.1;
                        j.since = now();
                        j.note = "Through TorBox".into();
                    });
                }
                Err(e) => self.not_sent(&job, e).await,
            }
            let _ = self.save();
        }
    }

    /// Sends it, unless the account already has it: from an earlier try, or because the user added it himself.
    async fn send_one(&self, t: &TorBox, job: &Job) -> Result<(Option<u64>, String), TorBoxError> {
        let (section, hash) = match &job.work {
            Work::Magnet { link } => (Section::Torrents, aria2_protocol::bittorrent::magnet::MagnetLink::parse(link).map(|m| m.info_hash_hex().to_ascii_lowercase()).unwrap_or_default()),
            Work::Torrent { path } => (Section::Torrents, std::fs::read(path).ok().and_then(|b| aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(&b).ok()).map(|m| hex::encode(m.network_info_hash())).unwrap_or_default()),
            _ => (Section::Webdl, String::new()),
        };
        let link = if let Work::Link { link } = &job.work { Some(link.as_str()) } else { None };
        let there = t.list(section).await?.into_iter().find(|e| e.error.is_none() && (!hash.is_empty() && e.hash == hash || link.is_some() && e.source.as_deref() == link));
        if let Some(e) = there {
            return Ok((Some(e.id), e.hash));
        }
        if job.step == Step::Sending && !hash.is_empty() && t.queued(section).await?.contains(&hash) {
            return Ok((None, hash));
        }
        self.edit(&job.id, |j| j.step = Step::Sending);
        let _ = self.save();
        let c = match &job.work {
            Work::Magnet { link } => t.add_magnet(link).await?,
            Work::Torrent { path } => {
                let bytes = std::fs::read(path).map_err(|_| TorBoxError { unreachable: false, retry: None, message: "The kept torrent file is gone".into() })?;
                t.add_torrent_file(&bytes).await?
            }
            Work::Link { link } => t.add_link(link, job.password.as_deref()).await?,
            Work::File { .. } => return Err(TorBoxError { unreachable: false, retry: None, message: "Nothing to send".into() }),
        };
        Ok((c.id, if c.hash.is_empty() { hash } else { c.hash }))
    }

    async fn not_sent(&self, job: &Job, e: TorBoxError) {
        if let Some(wait) = e.retry {
            self.edit(&job.id, |j| { j.step = Step::Waiting; j.after = now() + wait; j.note = format!("{} (next try in {})", e.message, minutes(wait)); });
            return;
        }
        if !e.unreachable {
            self.edit(&job.id, |j| { j.step = Step::Failed; j.note = e.message; });
            return;
        }
        if job.tries < 1 {
            self.edit(&job.id, |j| { j.tries += 1; j.after = now() + 3; j.note = e.message; });
            return;
        }
        // Without TorBox the add goes the ordinary way (DL-14).
        let o = options(&job.dir, job.plain);
        let added = match &job.work {
            Work::Magnet { link } => self.rpc.add_uri(&[link.clone()], &o).await,
            Work::Torrent { path } => match std::fs::read(path) {
                Ok(b) => self.rpc.add_file(false, base64::engine::general_purpose::STANDARD.encode(b), &o).await,
                Err(_) => Err(CallError::Rejected("the kept torrent file is gone".into())),
            },
            Work::Link { link } => {
                let own = Url::parse(link).ok().and_then(|u| host_for(&u));
                self.edit(&job.id, |j| match own {
                    Some(h) => { j.work = Work::File { source: Source::Host { host: h.id().into(), page: link.clone() } }; j.step = Step::Waiting; j.tries = 0; j.after = 0; j.note.clear(); }
                    None => { j.step = Step::Failed; j.note = e.message; }
                });
                return;
            }
            Work::File { .. } => return,
        };
        match added {
            Ok(_) => {
                if let Work::Torrent { path } = &job.work { let _ = std::fs::remove_file(path); }
                self.store().jobs.retain(|j| j.id != job.id);
                let _ = self.rpc.save_session().await;
            }
            Err(CallError::Rejected(e)) => self.edit(&job.id, |j| { j.step = Step::Failed; j.note = plain_error(&e); }),
            Err(CallError::Uncertain(_)) => self.edit(&job.id, |j| { j.step = Step::Failed; j.note = "The engine's answer was lost; look at the list before trying again".into(); }),
        }
    }

    /// Progress of what TorBox is fetching; what is ready becomes one job per file.
    async fn ask_torbox(&self) {
        for section in [Section::Torrents, Section::Webdl] {
            let jobs: Vec<Job> = self.store().jobs.iter().filter(|j| j.step == Step::Fetching && !j.paused && j.after <= now() && matches!(j.work, Work::Link { .. }) == (section == Section::Webdl)).cloned().collect();
            if jobs.is_empty() {
                continue;
            }
            let Some(t) = self.torbox() else {
                for j in &jobs { self.edit(&j.id, |j| j.note = "Waiting: TorBox is off or has no key".into()); }
                continue;
            };
            let list = match t.list(section).await {
                Ok(l) => l,
                Err(e) => {
                    // Kept: TorBox goes on fetching. A refused key is not asked with again every 5 seconds.
                    let wait = e.retry.unwrap_or(if e.unreachable { 15 } else { 60 });
                    for j in &jobs { self.edit(&j.id, |j| { j.note = e.message.clone(); j.after = now() + wait; }); }
                    continue;
                }
            };
            let queued = if jobs.iter().any(|j| find(&list, j).is_none()) { t.queued(section).await.unwrap_or_default() } else { HashSet::new() };
            for job in jobs {
                let Some(e) = find(&list, &job) else {
                    self.edit(&job.id, |j| {
                        if !j.hash.is_empty() && queued.contains(&j.hash) {
                            j.since = now();
                            j.note = "Waiting for a free place in TorBox".into();
                        } else if now().saturating_sub(j.since) > 90 {
                            j.step = Step::Failed;
                            j.remote = None;
                            j.note = "TorBox no longer has this download".into();
                        }
                    });
                    continue;
                };
                if let Some(error) = &e.error {
                    self.edit(&job.id, |j| { j.step = Step::Failed; j.remote = None; j.note = format!("TorBox: {error}"); });
                } else if e.ready && !e.files.is_empty() {
                    self.split(&job, section, e);
                } else {
                    self.edit(&job.id, |j| {
                        j.remote = Some(e.id);
                        j.since = now();
                        j.progress = e.progress;
                        j.speed = e.speed;
                        if e.size > 0 { j.size = e.size; }
                        if !e.name.is_empty() { j.name = text::safe_name(&e.name); }
                        j.note = format!("Through TorBox, {}", if e.state.is_empty() { "fetching" } else { &e.state });
                    });
                }
            }
            let _ = self.save();
        }
    }

    fn split(&self, job: &Job, section: Section, e: &Entry) {
        let chosen: Vec<&crate::torbox::File> = if job.selected_paths.is_empty() {
            e.files.iter().collect()
        } else {
            let matched = match_torbox_files(&e.files, &job.selected_paths, &e.name);
            if matched.len() != job.selected_paths.len() {
                self.edit(&job.id, |j| {
                    j.step = Step::Failed;
                    j.note = "A chosen file was not found in TorBox".into();
                });
                return;
            }
            matched
        };
        let mut s = self.store();
        let mut taken: HashSet<String> = s.jobs.iter().filter(|j| j.id != job.id).map(|j| path_key(&j.dir, &j.name)).collect();
        let files: Vec<Job> = chosen.into_iter().map(|f| {
            let mut dir = job.dir.clone();
            if e.files.len() > 1 {
                dir.extend(f.folder.iter().map(|p| text::safe_name(p)));
            }
            let name = unique(&mut taken, &dir, &text::safe_name(&f.name));
            Job {
                id: new_id(), work: Work::File { source: Source::TorBox { section, id: e.id, file: f.id } }, name, size: f.size, dir, unnamed: false, plain: job.plain, step: Step::Waiting,
                note: if f.infected { "Through TorBox; TorBox says this file is infected. Resume downloads it anyway".into() } else { "Through TorBox".into() },
                paused: f.infected, cached: false, remote: None, hash: String::new(), after: 0, tries: 0, since: now(), progress: 0.0, speed: 0, selected_paths: Vec::new(), options: job.options.clone(), start: job.start.clone(), password: None,
            }
        }).collect();
        if let Some(at) = s.jobs.iter().position(|j| j.id == job.id) {
            s.jobs.splice(at..=at, files);
        }
        drop(s);
        if let Work::Torrent { path } = &job.work {
            let _ = std::fs::remove_file(path);
        }
    }
}

fn find<'a>(list: &'a [Entry], job: &Job) -> Option<&'a Entry> {
    list.iter().find(|e| job.remote == Some(e.id)).or_else(|| list.iter().find(|e| !job.hash.is_empty() && e.hash == job.hash))
}

fn options(dir: &Path, plain: bool) -> Map<String, Value> {
    let mut o = Map::new();
    o.insert("dir".into(), json!(dir));
    if plain {
        o.insert("follow-torrent".into(), json!("false"));
        o.insert("follow-metalink".into(), json!("false"));
    }
    o
}

/// Merge per-download options from `addResolved` into `target`, preserving resolver headers (DL-26).
fn merge_plan_options(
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

fn norm_rel_path(p: &str) -> String {
    p.replace('\\', "/").trim_matches('/').to_ascii_lowercase()
}

/// Match chosen torrent file paths against TorBox's file list (DL-24).
/// TorBox paths may include the torrent's root folder name as a prefix.
fn match_torbox_files<'a>(
    files: &'a [crate::torbox::File],
    wanted: &[String],
    root_name: &str,
) -> Vec<&'a crate::torbox::File> {
    let root_prefix = {
        let r = norm_rel_path(root_name);
        if r.is_empty() { None } else { Some(format!("{r}/")) }
    };
    let mut out = Vec::new();
    for want in wanted {
        let w = norm_rel_path(want);
        if let Some(found) = files.iter().find(|f| {
            let full = if f.folder.is_empty() {
                norm_rel_path(&f.name)
            } else {
                norm_rel_path(&format!("{}/{}", f.folder.join("/"), f.name))
            };
            if full == w {
                return true;
            }
            if let Some(prefix) = &root_prefix {
                if full.strip_prefix(prefix) == Some(w.as_str()) {
                    return true;
                }
            }
            false
        }) {
            out.push(found);
        }
    }
    out
}

fn key_of(path: &str) -> String {
    path.replace('/', "\\").to_lowercase()
}

fn path_key(dir: &Path, name: &str) -> String {
    key_of(&dir.join(name).to_string_lossy())
}

/// `name`, or `name (2)` when another file of the same folder is to have it.
fn unique(taken: &mut HashSet<String>, dir: &Path, name: &str) -> String {
    let (stem, ext) = name.rsplit_once('.').filter(|(s, _)| !s.is_empty()).map_or((name, String::new()), |(s, e)| (s, format!(".{e}")));
    (1..)
        .map(|n| if n == 1 { name.to_string() } else { format!("{stem} ({n}){ext}") })
        .find(|n| taken.insert(path_key(dir, n)))
        .unwrap_or_else(|| name.to_string())
}

/// The engine's words without the call around them.
fn plain_error(e: &str) -> String {
    let inner = e.split_once("error: ").and_then(|(_, j)| serde_json::from_str::<Value>(j).ok()).and_then(|v| v["message"].as_str().map(str::to_string));
    inner.unwrap_or_else(|| e.to_string())
}

fn minutes(seconds: u64) -> String {
    if seconds < 90 { format!("{seconds} s") } else { format!("{} min", seconds.div_ceil(60)) }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn names_stay_apart_and_inside_their_folder() {
        let mut taken = HashSet::new();
        let dir = Path::new(r"D:\Out");
        assert_eq!(unique(&mut taken, dir, "a.zip"), "a.zip");
        assert_eq!(unique(&mut taken, dir, "A.zip"), "A (2).zip");
        assert_eq!(unique(&mut taken, dir, "a.zip"), "a (3).zip");
        assert_eq!(unique(&mut taken, Path::new(r"D:\Out\sub"), "a.zip"), "a.zip");
        assert_eq!(unique(&mut taken, dir, "noext"), "noext");
        assert_eq!(key_of("D:/Out/a.zip"), path_key(dir, "A.zip"));
    }

    #[test]
    fn the_store_keeps_no_password() {
        let job = Job { id: "job-1".into(), work: Work::File { source: Source::Host { host: "mediafire".into(), page: "https://a.example/1".into() } }, name: "a".into(), size: 1, dir: "D:\\Out".into(), unnamed: false, plain: false, step: Step::Adding, note: String::new(), paused: false, cached: false, remote: Some(3), hash: "ab".into(), after: 0, tries: 0, since: 5, progress: 0.5, speed: 9, selected_paths: Vec::new(), options: Map::new(), start: String::new(), password: Some("secret".into()) };
        let handed = Handed { source: Source::TorBox { section: Section::Webdl, id: 1, file: 2 }, note: "Through TorBox".into(), refreshed: true, password: Some("secret".into()) };
        let text = serde_json::to_string(&Store { jobs: vec![job], downloads: BTreeMap::from([("g1".to_string(), handed)]) }).unwrap();
        assert!(!text.contains("secret"));
        let back: Store = serde_json::from_str(&text).unwrap();
        assert_eq!((back.jobs[0].step, back.jobs[0].remote, back.downloads["g1"].refreshed), (Step::Adding, Some(3), true));
        assert_eq!(back.downloads["g1"].source, Source::TorBox { section: Section::Webdl, id: 1, file: 2 });
    }

    #[test]
    fn engine_errors_read_plainly() {
        assert_eq!(plain_error(r#"RPC aria2.addUri error: {"code":1,"message":"No URI"}"#), "No URI");
        assert_eq!((minutes(45), minutes(3600)), ("45 s".into(), "60 min".into()));
    }
}
