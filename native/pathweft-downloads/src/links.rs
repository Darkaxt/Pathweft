//! Resolved links on their way to the engine (DL-13, DL-14, DL-16). A plain link is handed over at once. A file of a host or
//! of TorBox waits here as a job, because its direct link expires: the link is asked for when the engine has a free place.
//! One task owns the state in links.json; the service's other parts talk to it through `Links`.

use crate::mega::crypt::FileKey;
use crate::modules::OwnedGids;
use crate::resolver::web::{Clients, RealWeb};
use crate::resolver::{TorBoxScope, host_for, text};
use crate::rpc_client::{CallError, RpcClient};
use crate::settings::Settings;
use crate::testing::OVERRIDES;
use crate::torbox::{Entry, Hoster, Section, TorBox, TorBoxError};
use base64::Engine;
use serde::{Deserialize, Serialize};
use serde_json::{Map, Value, json};
use std::collections::{BTreeMap, BTreeSet, HashMap, HashSet};
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, MutexGuard, RwLock};
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};
use tokio::sync::{Notify, oneshot, watch};
use url::Url;

mod accounts;
pub(crate) use torbox::settle_torbox;
mod add;
mod bad_output;
mod damaged;
mod blocked;
mod engine;
mod failure;
mod finished;
mod hand_over;
mod in_memory;
mod keys;
mod limits;
mod magnet_retry;
mod mirrors;
mod places;
mod programs;
mod replacement;
mod retry;
#[cfg(test)]
mod hand_over_tests;
mod session_file;
mod shared;
mod torbox;
mod torrent_add;
mod torrent_copies;
mod torrent_files;
mod torrent_select;
pub use torrent_select::TorrentSelect;
pub use accounts::SignedIn;
pub use add::{Plan, separate};
pub use keys::lend_keys;
use mirrors::Mirrors;
use torrent_copies::Placed;
pub use programs::{Go, Order, Routes, Take, gone, shown_name, waiting_for_choice};
pub(crate) use replacement::add_instead;
pub use session_file::filter_session;
pub use shared::texts;
pub use torrent_add::Joined;
pub use torrent_copies::PARTS;

pub(crate) struct PendingCaptcha {
    pub id: String,
    pub job: String,
    pub host: String,
    pub name: String,
    pub kind: String,
    pub site_key: Option<String>,
    pub page: Option<String>,
    pub action: Option<String>,
    pub invisible: bool,
    pub image_data: Option<String>,
    pub text: Option<String>,
    pub user_agent: String,
    pub asked_at: u64,
    pub tx: Option<oneshot::Sender<Option<String>>>,
}

const TICK: Duration = Duration::from_secs(2);
const TORBOX_EVERY: Duration = Duration::from_secs(5);
const HOSTERS_KEPT: Duration = Duration::from_secs(6 * 3600);

/// Where a file's direct link comes from, now and when it has to be asked for again.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(tag = "kind", rename_all = "lowercase")]
pub enum Source {
    Host {
        host: String,
        page: String,
        /// Of a file in a folder of Mega; nothing but this list and the engine gets it (HOST-17).
        #[serde(default, skip_serializing_if = "Option::is_none", with = "keys::stored")]
        key: Option<FileKey>,
    },
    TorBox { section: Section, id: u64, file: u64 },
    /// A plain address, kept when the file has others (DL-35).
    Direct {
        url: String,
        #[serde(default)]
        referer: Option<String>,
        #[serde(skip)]
        cookie: Option<String>,
    },
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(tag = "kind", rename_all = "lowercase")]
enum Work {
    /// One file whose link is asked for when it is its turn.
    File { source: Source },
    /// Still to be fetched by TorBox.
    Magnet { link: String },
    Torrent { path: PathBuf },
    Link {
        link: String,
        #[serde(default, skip_serializing_if = "Option::is_none", with = "keys::stored")]
        key: Option<FileKey>,
    },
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

/// What a submission of another program wants of a job that goes through TorBox (docs/DOWNLOADS-PARITY.md, Contract 3 and 4).
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct Asked {
    /// The submission and the number of its link.
    mark: String,
    /// It may start here as an ordinary torrent when TorBox cannot be reached.
    upload: bool,
    /// Its files wait until they are chosen.
    choose: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    torrent_select: Option<TorrentSelect>,
}

/// A job of a submission that became one download per file: written down with the jobs until programs.json has it too.
#[derive(Debug, Clone, Serialize, Deserialize)]
struct Parted {
    from: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    mark: Option<String>,
    choose: bool,
    files: Vec<PartedFile>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
struct PartedFile {
    id: String,
    /// The chosen path it stands for; empty when all were taken.
    wanted: String,
    shown: String,
    size: u64,
    /// Where it is copied to, when another request has it fetched to a folder of its own (TORR-08).
    #[serde(default, skip_serializing_if = "String::is_empty")]
    at: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
struct Job {
    id: String,
    work: Work,
    name: String,
    #[serde(default)]
    size: u64,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    size_precision: Option<crate::resolver::text::SizePrecision>,
    dir: PathBuf,
    /// The share did not say the name; the direct link's answer does.
    #[serde(default)]
    unnamed: bool,
    /// A linked .torrent or .metalink stays a file (DL-11).
    #[serde(default)]
    plain: bool,
    #[serde(default)]
    step: Step,
    /// Its id in the engine while it is handed over, written down before the engine is asked (#470, #476).
    #[serde(default, skip_serializing_if = "String::is_empty")]
    gid: String,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    failure_episode: String,
    #[serde(default)]
    note: String,
    #[serde(default)]
    paused: bool,
    #[serde(default)]
    cached: bool,
    #[serde(default)]
    remote: Option<u64>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    torbox_recovery: Option<torbox::Recovery>,
    #[serde(default)]
    hash: String,
    /// Not before this time (seconds since 1970).
    #[serde(default)]
    after: u64,
    #[serde(default)]
    tries: u32,
    /// Consecutive complete TorBox polls in which the remote item was absent; not carried across restarts.
    #[serde(skip)]
    missing_polls: u8,
    #[serde(skip)]
    progress: f64,
    #[serde(skip)]
    remote_sample: Option<torbox::RemoteSample>,
    /// Selected file paths for a TorBox torrent job (DL-24, matched by path).
    #[serde(default)]
    selected_paths: Vec<String>,
    /// Per-download options (without passwords) carried to hand_over (DL-26).
    #[serde(default, serialize_with = "in_memory::written")]
    options: Map<String, Value>,
    /// Start mode ("now", "next", "paused") carried to hand_over (DL-25).
    #[serde(default)]
    start: String,
    /// It was in the engine before; its link stopped working or the user tried it again.
    #[serde(default)]
    again: bool,
    /// What it had of the file when its new address was asked for (DL-34).
    #[serde(default)]
    had: u64,
    #[serde(default)]
    restart_416_used: bool,
    #[serde(default)]
    single_use: bool,
    /// Tries in a row that found the site busy or out of reach (DL-46).
    #[serde(default)]
    busy: u32,
    /// Those of them in a row that brought no answer at all.
    #[serde(default)]
    silent: u32,
    /// Tries in a row that got no link from the site at all.
    #[serde(default)]
    no_link: u32,
    /// The name that gave no usable address when the link was last asked for (DL-32).
    #[serde(default)]
    unresolved: String,
    /// All its addresses when it has several (DL-35).
    #[serde(default)]
    mirrors: Mirrors,
    /// It goes on with another of them, which may be asked for a fresh link of its own.
    #[serde(default)]
    turned: bool,
    /// Of a submission that sent it through TorBox.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    asked: Option<Asked>,
    /// Damaged-file retry count carried with this download (#715).
    #[serde(default, skip_serializing_if = "damaged::Damage::is_empty")]
    damage: damaged::Damage,
    /// Account used for this download's address/transfer; empty when anonymous (#707, #718).
    #[serde(default, skip_serializing_if = "String::is_empty")]
    account_user: String,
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
    /// Its one fresh link has been used; one that brought more of the file earns the next (DL-34).
    #[serde(default)]
    refreshed: bool,
    #[serde(default)]
    had: u64,
    #[serde(default)]
    restart_416_used: bool,
    #[serde(default)]
    single_use: bool,
    #[serde(default)]
    busy: u32,
    #[serde(default)]
    silent: u32,
    /// Its one fresh link is being asked for this moment.
    #[serde(skip)]
    renewing: bool,
    #[serde(default)]
    mirrors: Mirrors,
    /// Where its file was meant to go, for comparing; empty when the site gave no name (DL-38).
    #[serde(default)]
    key: String,
    #[serde(default)]
    size: u64,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    size_precision: Option<crate::resolver::text::SizePrecision>,
    /// Damaged-file retry count carried with this download (#715).
    #[serde(default, skip_serializing_if = "damaged::Damage::is_empty")]
    damage: damaged::Damage,
    /// Account used for this download's address/transfer; empty when anonymous (#707, #718).
    #[serde(default, skip_serializing_if = "String::is_empty")]
    account_user: String,
    /// The file was found with no byte in it. The engine's list has that too, once it is read.
    #[serde(skip)]
    empty: bool,
    /// When this run handed it over: the engine's list may be older.
    #[serde(skip)]
    at: u64,
    #[serde(skip)]
    password: Option<String>,
}

/// A failed row of the engine that is being added again: written down before the add, so that a lost answer or a crash neither
/// doubles nor loses it. Until it is closed the old id owns both rows.
#[derive(Debug, Clone, Serialize, Deserialize)]
struct Moving {
    to: String,
    since: u64,
    /// What it takes to start again when neither row is left.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    row: Option<replacement::Row>,
}

#[derive(Clone, Default, Serialize, Deserialize)]
struct Store {
    #[serde(skip)]
    torbox_recovery_dirty: bool,
    /// The files that a failed torrent wants, by its id, while it joins another download of the torrent: both keep their places (#972).
    #[serde(default, skip_serializing_if = "BTreeMap::is_empty")]
    joins: BTreeMap<String, Vec<torrent_files::Want>>,
    /// Of these the programs choose their files once the other download knows their names.
    #[serde(default, skip_serializing_if = "BTreeMap::is_empty")]
    later: BTreeMap<String, replacement::Later>,
    #[serde(default)]
    jobs: Vec<Job>,
    #[serde(default)]
    downloads: BTreeMap<String, Handed>,
    /// Rows of the engine whose download goes on under another id, until the engine has let go of them.
    #[serde(default)]
    replaced: BTreeSet<String>,
    /// Rows being added again under the id that was chosen for them.
    #[serde(default)]
    moving: BTreeMap<String, Moving>,
    /// The parts of link lists that waiting jobs own, by the id of the job (#885).
    #[serde(default, skip_serializing_if = "BTreeMap::is_empty")]
    stages: BTreeMap<String, replacement::Stages>,
    /// The ids downloads had a moment ago, with their new ones: a list that was read before the change still has the old one.
    #[serde(skip)]
    moved: HashMap<String, (String, u64)>,
    /// New ids of programs' files, written down with the change itself until programs.json has them too (#489).
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    renamed: Vec<(String, String)>,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    parted: Vec<Parted>,
    /// What the engine does not know of the files of torrents (torrent_files.rs).
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    torrents: Vec<torrent_files::Kept>,
    /// The torrents that an earlier version left have their owner written down (#966).
    #[serde(default)]
    owners_known: bool,
    /// Torrents that were asked of TorBox more than once, and which of its files belong together (torbox/same.rs).
    #[serde(default, skip_serializing_if = "torbox::Kept::is_empty")]
    through: torbox::Kept,
    /// The revision of the site files its failures were met with.
    #[serde(default)]
    hosts: u64,
    /// DL-32: what stands on a blocked name, and what goes on once it has an address.
    #[serde(default, skip_serializing_if = "shared::Names::is_empty")]
    names: shared::Names,
    /// Until when Mega is not asked again (limits.rs).
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    limits: Vec<limits::Limit>,
    /// Legacy page-keyed damage map from older links.json; dropped on startup (#715, #722).
    #[serde(default, rename = "damaged", skip_serializing)]
    legacy_damaged: BTreeMap<String, Value>,
}

pub struct Links {
    rpc: RpcClient,
    clients: Arc<RwLock<Clients>>,
    settings: Arc<RwLock<Settings>>,
    dir: PathBuf,
    owned: OwnedGids,
    /// The ids whose keys the engine has from here.
    lent: Mutex<HashSet<u64>>,
    store: Mutex<Store>,
    /// TorBox's hosts and when they were asked for.
    hosters: Mutex<Option<(Instant, Vec<Hoster>)>>,
    /// Downloads being added again this moment (DL-26): two calls must not make two of one.
    again: Mutex<HashSet<String>>,
    /// Failed downloads that only the user starts again, and the engine's counts when they were last looked at (DL-46).
    stays_failed: Mutex<HashSet<String>>,
    looked_at: Mutex<String>,
    magnets: magnet_retry::Magnets,
    /// How many names are looked up at a time (DL-32).
    lookups: tokio::sync::Semaphore,
    /// What other programs submitted (docs/DOWNLOADS-PROGRAMS.md).
    programs: Arc<programs::Programs>,
    accounts: accounts::Accounts,
    finished: finished::Finished,
    shared: shared::Shared,
    torrents: torrent_files::Torrents,
    /// Jobs currently resolving `direct` in their own task (HOST-04, HOST-05): job id -> cancel tx.
    in_flight: Mutex<HashMap<String, watch::Sender<bool>>>,
    /// Pending user CAPTCHAs (HOST-05).
    captchas: Mutex<Vec<PendingCaptcha>>,
    /// The event of Pathweft's window, set when a CAPTCHA waits.
    pub(crate) ask_event: std::sync::OnceLock<String>,
    /// How many may run at once (DL-48).
    places: Mutex<places::Places>,
    permits: Arc<aria2_core::request::request_group_man::StartPermits>,
    wake: Notify,
    admit_wake: Notify,
    #[cfg(test)]
    test_torbox: Mutex<Option<TorBox>>,
}

fn now() -> u64 {
    let now = SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default().as_secs();
    #[cfg(test)]
    let now = now + LATER.get();
    now
}

#[cfg(test)]
thread_local! {
    /// By so many seconds a test's clock is ahead.
    static LATER: std::cell::Cell<u64> = const { std::cell::Cell::new(0) };
}

fn new_id() -> String {
    format!("job-{}", hex::encode(rand::random::<[u8; 6]>()))
}

impl Links {
    pub fn new(
        rpc: RpcClient,
        clients: Arc<RwLock<Clients>>,
        settings: Arc<RwLock<Settings>>,
        permits: Arc<aria2_core::request::request_group_man::StartPermits>,
        downloads_dir: &Path,
        owned: OwnedGids,
    ) -> Result<Arc<Self>, String> {
        let file = downloads_dir.join("links.json");
        // A list that cannot be read is not an empty one: that would be saved over it.
        let mut store = match session_file::read_there(&file)? {
            Some(raw) => serde_json::from_slice(&raw).unwrap_or_else(|_| {
                // A damaged file is kept beside the new one.
                let _ = std::fs::rename(&file, file.with_extension("damaged.json"));
                tracing::warn!("links.json was damaged and is set aside");
                Store::default()
            }),
            None => Store { owners_known: !downloads_dir.join("session.txt").exists(), ..Default::default() },
        };
        store.downloads.values_mut().for_each(Handed::after_a_start);
        let mut migrated = store.migrate_failure_episodes();
        migrated |= store.migrate_torbox_recovery();
        migrated |= store.migrate_limits();
        if !store.legacy_damaged.is_empty() {
            store.legacy_damaged.clear();
            migrated = true;
        }
        let again = store.newer_hosts(crate::resolver::ext::load::current_revision(downloads_dir));
        if again > 0 {
            tracing::info!("Newer site files: {again} failed downloads are asked for again");
        }
        let accounts = accounts::Accounts::new(downloads_dir, Arc::clone(&settings));
        let links = Self { rpc, clients, settings, dir: downloads_dir.to_path_buf(), owned, lent: Mutex::default(), store: Mutex::new(store), hosters: Mutex::default(), again: Mutex::default(), stays_failed: Mutex::default(), looked_at: Mutex::default(), magnets: Default::default(), lookups: tokio::sync::Semaphore::new(8), programs: programs::Programs::open(downloads_dir)?, accounts, finished: finished::Finished::open(downloads_dir), shared: Default::default(), torrents: Default::default(), in_flight: Mutex::default(), captchas: Mutex::default(), ask_event: std::sync::OnceLock::new(), places: Mutex::default(), permits, wake: Notify::new(), admit_wake: Notify::new(), #[cfg(test)] test_torbox: Mutex::default() };
        if migrated {
            let _ = links.save();
        }
        links.follow_renamed();
        links.claim_jobs();
        links.share_owned();
        Ok(Arc::new(links))
    }

    fn store(&self) -> MutexGuard<'_, Store> {
        self.store.lock().unwrap_or_else(|e| e.into_inner())
    }

    pub(crate) fn settings(&self) -> Settings {
        self.settings.read().map(|s| s.clone()).unwrap_or_default()
    }

    fn share_owned(&self) {
        self.lend_keys();
        if let Ok(mut o) = self.owned.write() {
            let s = self.store();
            *o = s.downloads.keys().chain(&s.replaced).chain(s.in_moves()).chain(s.adding()).cloned().collect();
        }
    }

    fn save(&self) -> Result<(), String> {
        let r = self.write(&mut self.store());
        if let Err(e) = &r {
            tracing::warn!("{e}");
        }
        r
    }

    fn edit(&self, id: &str, change: impl FnOnce(&mut Job)) {
        let failed = self.store().jobs.iter_mut().find(|j| j.id == id).is_some_and(|j| {
            let before = j.step == Step::Failed;
            change(j);
            !before && j.step == Step::Failed
        });
        if failed {
            self.signal_failure();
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
        #[cfg(test)]
        if let Some(t) = self.test_torbox.lock().unwrap_or_else(|e| e.into_inner()).clone() {
            return Some(t);
        }
        let key = crate::win::read_credential(&OVERRIDES.credential).filter(|k| !k.trim().is_empty())?;
        Some(TorBox::new(Arc::new(RealWeb::new(self.clients(), None)), key))
    }

    #[cfg(test)]
    pub(crate) fn set_test_torbox_account(&self, account: TorBox, use_for: &str) {
        *self.test_torbox.lock().unwrap_or_else(|e| e.into_inner()) = Some(account);
        let mut s = self.settings.write().unwrap();
        s.torbox.enabled = true;
        s.torbox.for_what = use_for.into();
    }

    #[cfg(test)]
    pub(crate) fn enable_test_torbox(&self, use_for: &str, domains: &[&str]) {
        self.set_test_torbox_account(TorBox::new(Arc::new(RealWeb::new(self.clients(), None)), "test-key".into()), use_for);
        let hosters: Vec<Hoster> = domains.iter().map(|d| Hoster { name: (*d).into(), domains: vec![(*d).into()], up: true, stream: false, ..Default::default() }).collect();
        *self.hosters.lock().unwrap_or_else(|e| e.into_inner()) = Some((Instant::now(), hosters));
    }

    pub fn sites(&self) -> Vec<crate::settings::SiteSignIn> {
        self.settings().sites
    }

    pub fn data_dir(&self) -> &Path {
        &self.dir
    }

    /// Pending CAPTCHAs for `pathweft.captchas` (HOST-05).
    pub fn captchas(&self) -> Value {
        let files: HashMap<String, String> = self.store().jobs.iter().map(|j| (j.id.clone(), j.name.clone())).collect();
        let list = self.captchas.lock().unwrap_or_else(|e| e.into_inner());
        json!(list.iter().map(|c| json!({
            "file": files.get(&c.job),
            "id": c.id,
            "job": c.job,
            "host": c.host,
            "name": c.name,
            "kind": c.kind,
            "siteKey": c.site_key,
            "page": c.page,
            "action": c.action,
            "invisible": c.invisible,
            "imageData": c.image_data,
            "text": c.text,
            "userAgent": c.user_agent,
            "askedAt": c.asked_at,
        })).collect::<Vec<_>>())
    }

    /// Deliver a user's CAPTCHA answer (`pathweft.captchaAnswer`).
    pub fn captcha_answer(&self, id: &str, answer: String) -> bool {
        let mut list = self.captchas.lock().unwrap_or_else(|e| e.into_inner());
        let Some(pos) = list.iter().position(|c| c.id == id) else { return false };
        let mut cap = list.remove(pos);
        if let Some(tx) = cap.tx.take() {
            let _ = tx.send(Some(answer));
        }
        true
    }

    /// Cancel a pending CAPTCHA (`pathweft.captchaCancel`).
    pub fn captcha_cancel(&self, id: &str) -> bool {
        let mut list = self.captchas.lock().unwrap_or_else(|e| e.into_inner());
        let Some(pos) = list.iter().position(|c| c.id == id) else { return false };
        let mut cap = list.remove(pos);
        if let Some(tx) = cap.tx.take() {
            let _ = tx.send(None);
        }
        true
    }

    fn cancel_in_flight(&self, job_id: &str) {
        if let Some(tx) = self.in_flight.lock().unwrap_or_else(|e| e.into_inner()).get(job_id) {
            let _ = tx.send(true);
        }
        // Dropping its sender answers "not answered".
        self.captchas.lock().unwrap_or_else(|e| e.into_inner()).retain(|c| c.job != job_id);
    }

    /// DL-24: what waits for its files to be chosen, by the engine's own word.
    pub async fn paused_metadata_notes(&self) -> BTreeMap<String, String> {
        self.wait_for_choice().await.unwrap_or_default().into_iter().map(|(gid, _)| (gid, "Choose files".to_string())).collect()
    }

    /// The same by their ids, each with what is to be chosen from: itself, or the link list it is a file of. An error is not "none" (#781).
    async fn wait_for_choice(&self) -> Result<Vec<(String, String)>, String> {
        let waiting = self.rpc.tell_waiting_all_keys(&["gid", "pathweftChoose", "pathweftMark"]).await?;
        let one = |item: &Value| {
            let gid = item["gid"].as_str()?;
            let list = item["pathweftMark"].as_str().and_then(|m| m.split_once('/')).map(|(list, _)| list);
            Some((gid.to_string(), list.unwrap_or(gid).to_string()))
        };
        Ok(waiting.iter().filter(|item| item["pathweftChoose"] == "true").filter_map(one).collect())
    }

    /// What TorBox can take now; its host list is asked for every six hours when `account` is allowed.
    pub async fn scope(&self, account: bool) -> TorBoxScope {
        self.scope_with(account, self.torbox()).await
    }

    pub(crate) async fn scope_with(&self, account: bool, torbox: Option<TorBox>) -> TorBoxScope {
        let s = self.settings().torbox;
        let Some(torbox) = torbox else { return TorBoxScope::default() };
        let mut scope = TorBoxScope { torrents: s.torrents(), ..Default::default() };
        if s.hosters() {
            let kept = self.hosters.lock().unwrap_or_else(|e| e.into_inner()).as_ref().filter(|(t, _)| t.elapsed() < HOSTERS_KEPT).map(|(_, d)| d.clone());
            let sites = match kept {
                Some(d) => d,
                None if account => self.torbox_sites(&torbox).await.unwrap_or_else(|e| {
                    tracing::warn!("TorBox's host list: {}", e.message);
                    Vec::new()
                }),
                None => Vec::new(),
            };
            (scope.domains, scope.streams) = (crate::torbox::domains(&sites, false), crate::torbox::domains(&sites, true));
        }
        scope
    }

    /// TorBox's sites as they are now (DL-33); links go by this list from then on.
    pub async fn torbox_sites(&self, account: &TorBox) -> Result<Vec<Hoster>, TorBoxError> {
        let sites = account.hosters().await?;
        *self.hosters.lock().unwrap_or_else(|e| e.into_inner()) = Some((Instant::now(), sites.clone()));
        Ok(sites)
    }

    /// Which of these TorBox has; None when it was not asked or did not answer.
    pub async fn cached(&self, hashes: Vec<String>) -> Option<HashSet<String>> {
        self.torbox()?.cached(&hashes).await.ok()
    }

    // --- the list ---

    /// The jobs as rows, and the notes of the downloads that came from them. `failed` are the rows the caller has as failed: it is told
    /// which of them go on by themselves (DL-46), and under which id one does that was added again meanwhile.
    /// `complete` are its complete rows: one of them may be a page in place of the file, before the next address is asked (#470).
    pub async fn view(&self, failed: Vec<String>, complete: Vec<String>) -> Result<Value, String> {
        const VIEW_KEYS: &[&str] = &["gid", "status", "errorCode", "errorMessage", "totalLength", "completedLength", "writtenFile", "infoHash", "pathweftFiles"];
        let stopped = if self.may_come_back(&failed) || self.may_be_a_page(&complete) { self.rpc.tell_stopped_all_keys(VIEW_KEYS).await? } else { Vec::new() };
        let asking: HashSet<String> = self.captchas.lock().unwrap_or_else(|e| e.into_inner()).iter().map(|c| c.job.clone()).collect();
        let turn = self.turn();
        let s = self.store();
        let on_the_way = self.on_the_way();
        let chooses = self.programs.torbox_waits();
        let returning = self.returning(&s, &failed, &complete, &stopped);
        let at = now();
        let jobs: Vec<Value> = s.jobs.iter().map(|j| {
            let torbox = !matches!(j.work, Work::File { source: Source::Host { .. } | Source::Direct { .. } });
            let mut row = json!({
                "id": j.id, "name": j.name, "size": j.size, "dir": j.dir, "torbox": torbox,
                "done": j.done(), "speed": j.remote_speed(at),
                "state": if j.step == Step::Failed { "failed" } else if j.paused || j.torbox_on_hold() { "paused" } else if j.step == Step::Fetching { "fetching" } else { "waiting" },
                "note": j.row_note(on_the_way.contains(&j.id), &turn), "unresolved": j.unresolved, "from": j.from(asking.contains(&j.id)),
                "again": j.again_in(at),
                "withAccount": !j.account_user.is_empty(),
                // CHO-2: the torrent whose files are still to be chosen, the same for each of its files.
                "chooses": if j.torbox_on_hold() { None } else { chooses.get(&j.id) },
            });
            if let Some(phase) = j.torbox_phase() { row["phase"] = json!(phase); }
            j.with_failure_episode(row)
        }).collect();
        let notes: Map<String, Value> = s.downloads.iter().filter(|(_, d)| !d.note.is_empty()).map(|(g, d)| (g.clone(), json!(d.note))).collect();
        let sources: Map<String, Value> = s.downloads.iter().map(|(g, d)| (g.clone(), d.from())).collect();
        let with_account: Map<String, Value> = s.downloads.iter().filter(|(_, d)| !d.account_user.is_empty()).map(|(g, _)| (g.clone(), json!(true))).collect();
        let moved = s.recent_moved(now());
        // One the engine is just taking is still shown as its job (#470).
        let replaced: Vec<&String> = s.replaced.iter().chain(s.adding()).collect();
        let (for_name, allowed) = Self::names_told(&s);
        Ok(json!({ "jobs": jobs, "notes": notes, "sources": sources, "withAccount": with_account, "replaced": replaced, "returning": returning, "moved": moved, "unpack": self.unpack_notes(), "forName": for_name, "allowed": allowed, "torrents": s.torrents_told(), "torboxSets": Self::torbox_sets(&s), "savedTorBoxHolds": s.saved_torbox_holds() }))
    }

    /// Takes the job off the list. What TorBox already has stays in the account.
    pub fn remove(&self, id: &str) -> bool {
        let gone = {
            let mut s = self.store();
            // Being handed over this moment: it is about to be an ordinary download.
            let gone = s.jobs.iter().position(|j| j.id == id && j.step != Step::Adding).map(|i| s.jobs.remove(i));
            if gone.is_some() {
                s.moved.retain(|_, (to, _)| to != id);
            }
            gone
        };
        if let Some(Job { work: Work::Torrent { path }, .. }) = &gone {
            let _ = std::fs::remove_file(path);
        }
        if gone.is_some() {
            self.cancel_in_flight(id);
            let _ = self.save();
        }
        gone.is_some()
    }

    /// Pause, resume, or try a failed one again; None for every job. Nothing is changed when it cannot be written down (#476).
    pub fn pause(&self, id: Option<&str>, paused: bool) -> Result<usize, String> {
        if !paused && id.is_some_and(|id| self.store().saved_torbox_holds().contains_key(id)) {
            return Err(Self::SAVED_TORBOX_HOLD.into());
        }
        let one = id.map(|id| vec![id.to_string()]);
        let (changed, waits) = self.pause_these(one.as_deref(), paused, true)?;
        if !paused && id.is_some_and(|id| self.store().saved_torbox_holds().contains_key(id)) {
            return Err(Self::SAVED_TORBOX_HOLD.into());
        }
        if id.is_some_and(|id| waits.contains_key(id)) { return Err(Self::PROGRAM_CHOICE_REQUIRED.into()); }
        Ok(changed.len())
    }

    const SAVED_TORBOX_HOLD: &str = "The saved TorBox download is on hold";
    const PROGRAM_CHOICE_REQUIRED: &str = "On hold until the requesting program chooses files; there is no desktop chooser for these candidates.";

    /// Only the program's explicit take may start a candidate before its selection is recorded.
    fn start_chosen_job(&self, id: &str) -> Result<(), String> {
        if self.pause_shared_job(id, false)? || !self.pause_these(Some(&[id.to_string()]), false, false)?.0.is_empty() {
            Ok(())
        } else {
            Err("It is being handed over this moment; try again".into())
        }
    }

    /// CHO-2: when `keep_candidates` is set, resuming leaves unchosen jobs held. Returns changed ids and held ids with their torrents.
    pub(super) fn pause_these(&self, ids: Option<&[String]>, paused: bool, keep_candidates: bool) -> Result<(Vec<String>, HashMap<String, String>), String> {
        self.change_job_pause(ids, paused, keep_candidates, None)
    }

    fn change_job_pause(&self, ids: Option<&[String]>, paused: bool, keep_candidates: bool, candidate: Option<(&str, &str)>) -> Result<(Vec<String>, HashMap<String, String>), String> {
        let mut changed = Vec::new();
        let mut s = self.store();
        // In this order, as in `part_job`: a job that becomes its files meanwhile is met with them (#767).
        let waits = if !paused && (keep_candidates || candidate.is_some()) { self.programs.torbox_waits() } else { HashMap::new() };
        let unchosen = if let Some((id, choice)) = candidate {
            if !waits.get(id).is_some_and(|mark| mark == choice) || !s.jobs.iter().any(|j| j.id == id && j.paused && j.step == Step::Waiting
                && matches!(j.work, Work::File { source: Source::TorBox { section: Section::Torrents, .. } })) {
                return Err("This file is no longer a held TorBox candidate; look at the list again.".into());
            }
            HashMap::new()
        } else { waits };
        let before = (s.jobs.clone(), s.names.clone());
        let saved = s.saved_torbox_holds();
        match ids {
            Some(ids) => ids.iter().filter(|i| !saved.contains_key(*i) && !unchosen.contains_key(*i)).for_each(|i| s.names.left_to_the_user(Some(i))),
            None if saved.is_empty() => s.names.left_to_the_user(None),
            None => s.names.left_to_the_user_except(&saved),
        }
        for j in s.jobs.iter_mut().filter(|j| ids.is_none_or(|i| i.contains(&j.id)) && !unchosen.contains_key(&j.id)) {
            if j.torbox_on_hold() {
                if paused && !j.paused {
                    j.paused = true;
                    changed.push(j.id.clone());
                }
                continue;
            }
            if j.step == Step::Failed && paused {
                continue;
            }
            j.paused = paused;
            j.missing_polls = 0;
            if !paused && j.step == Step::Failed {
                j.anew();
            } else if !paused {
                (j.after, j.tries, j.busy, j.silent, j.no_link) = (0, 0, 0, 0, 0);
                j.mirrors.forget_tries();
                j.mirrors.forget_names();
                j.unresolved.clear();
            }
            changed.push(j.id.clone());
        }
        if !paused {
            s.names.by_hand.extend(changed.iter().cloned());
        }
        if changed.is_empty() && s.names == before.1 {
            return Ok((changed, unchosen));
        }
        let written = if let Some((id, _)) = candidate { self.write_claimed_candidate(&mut s, id) } else { self.write(&mut s) };
        if let Err(e) = written {
            tracing::warn!("{e}");
            (s.jobs, s.names) = before;
            return Err(if candidate.is_some() { "The candidate could not be released; it remains paused" } else { "The list of downloads could not be saved, so nothing was changed" }.into());
        }
        drop(s);
        if paused {
            changed.iter().for_each(|id| self.cancel_in_flight(id));
        }
        self.wake_all();
        Ok((changed, unchosen))
    }

    pub(super) fn wake_all(&self) {
        self.wake.notify_one();
        self.admit_wake.notify_one();
    }

    // --- the task ---

    pub async fn run(self: Arc<Self>, shutdown: watch::Receiver<bool>) {
        let events = Self::engine_events();
        self.after_restart();
        let files = tokio::spawn(Arc::clone(&self).torrent_loop(events, shutdown.clone()));
        let admit = tokio::spawn(Arc::clone(&self).admit_loop(shutdown.clone()));
        let speeds = tokio::spawn(Arc::clone(&self).speed_loop(shutdown.clone()));
        self.rounds(shutdown).await;
        let _ = admit.await;
        let _ = speeds.await;
        let _ = files.await;
        // Waits and CAPTCHAs sit on their own threads: they must not hold up the service's stop.
        let open: Vec<String> = self.in_flight.lock().unwrap_or_else(|e| e.into_inner()).keys().cloned().collect();
        for id in open {
            self.cancel_in_flight(&id);
        }
        self.finished.flush();
    }

    async fn rounds(self: &Arc<Self>, mut shutdown: watch::Receiver<bool>) {
        let mut torbox_at = Instant::now() - TORBOX_EVERY;
        let mut names_at = Instant::now();
        let mut pruned = Instant::now();
        loop {
            tokio::select! {
                _ = shutdown.changed() => if *shutdown.borrow() { return },
                _ = tokio::time::sleep(TICK) => {}
                _ = self.wake.notified() => {}
            }
            let round = async {
                self.drop_replaced().await;
                self.freshen().await;
                self.send_to_torbox().await;
                if torbox_at.elapsed() >= TORBOX_EVERY {
                    self.ask_torbox().await;
                    torbox_at = Instant::now();
                }
                if names_at.elapsed() >= shared::LOOK_EVERY {
                    self.follow_names().await;
                    names_at = Instant::now();
                }
                self.follow_finished().await;
                self.follow_programs().await;
                if pruned.elapsed() >= Duration::from_secs(600) {
                    self.forget_gone().await;
                    self.forget_torrents().await;
                    pruned = Instant::now();
                }
                self.admit_wake.notify_one(); // not its own wake: the rounds would never pause
            };
            // A slow site must not hold up the service's stop.
            tokio::select! {
                _ = round => {}
                _ = async { while !*shutdown.borrow_and_update() { if shutdown.changed().await.is_err() { break } } } => return,
            }
        }
    }

    async fn everything(&self) -> Result<Vec<Value>, String> {
        const ALL_KEYS: &[&str] = &[
            "gid", "status", "totalLength", "completedLength", "uploadLength", "downloadSpeed",
            "uploadSpeed", "dir", "errorCode", "errorMessage", "infoHash", "seeder", "bittorrent",
            "stopping", "writtenFile", "belongsTo", "pathweftSize", "pathweftMark", "pathweftChoose",
            "pathweftFiles", "pathweftListed",
        ];
        let mut all = self.rpc.tell_active_keys(ALL_KEYS).await?;
        all.extend(self.rpc.tell_waiting_all_keys(ALL_KEYS).await?);
        all.extend(self.rpc.tell_stopped_all_keys(ALL_KEYS).await?);
        for d in &all {
            // Not written down it is before anything is done with that torrent.
            let _ = self.keep_listed(d);
        }
        self.know_owners(&all).await?;
        Ok(all)
    }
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
        let job = Job { id: "job-1".into(), work: Work::File { source: Source::Host { host: "mediafire".into(), page: "https://a.example/1".into(), key: None } }, name: "a".into(), size: 1, size_precision: None, dir: "D:\\Out".into(), unnamed: false, plain: false, step: Step::Adding, gid: String::new(), failure_episode: String::new(), note: String::new(), paused: false, cached: false, remote: Some(3), hash: "ab".into(), after: 0, tries: 0, torbox_recovery: None, missing_polls: 0, progress: 0.5, remote_sample: None, selected_paths: Vec::new(), options: Map::new(), start: String::new(), again: false, had: 0, restart_416_used: false, single_use: false, busy: 0, silent: 0, no_link: 0, unresolved: String::new(), mirrors: Mirrors::default(), turned: false, asked: None, damage: Default::default(), account_user: String::new(), password: Some("secret".into()) };
        let handed = Handed { source: Source::TorBox { section: Section::Webdl, id: 1, file: 2 }, note: "Through TorBox".into(), refreshed: true, had: 0, restart_416_used: false, single_use: false, busy: 0, silent: 0, renewing: false, mirrors: Mirrors::default(), key: String::new(), size: 0, size_precision: None, damage: Default::default(), account_user: String::new(), empty: false, at: 0, password: Some("secret".into()) };
        let text = serde_json::to_string(&Store { jobs: vec![job], downloads: BTreeMap::from([("g1".to_string(), handed)]), hosts: 1, ..Default::default() }).unwrap();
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

    #[tokio::test]
    async fn scope_without_account_makes_no_account_calls() {
        struct CountingWeb(std::sync::atomic::AtomicUsize);
        #[async_trait::async_trait]
        impl crate::resolver::web::Web for CountingWeb {
            async fn send(&self, _req: crate::resolver::web::Req) -> Result<crate::resolver::web::Resp, String> {
                self.0.fetch_add(1, std::sync::atomic::Ordering::SeqCst);
                Err("unexpected account call".into())
            }
            fn cookie(&self, _url: &str, _name: &str) -> Option<String> { None }
            fn set_cookie(&self, _url: &str, _name: &str, _value: &str) {}
            fn cookie_header(&self, _url: &str) -> Option<String> { None }
            fn user_agent(&self, _url: &str) -> String { String::new() }
        }

        let rpc = replacement::tests::mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": {} })).await;
        let (links, dir) = replacement::tests::test_links(rpc);
        links.settings.write().unwrap().torbox.enabled = true;
        let web = Arc::new(CountingWeb(Default::default()));
        let account = TorBox::new(Arc::clone(&web) as Arc<dyn crate::resolver::web::Web>, "key".into());
        // Empty host cache without account right: uses settings for torrents, makes zero account calls.
        let cold = links.scope_with(false, Some(account)).await;
        assert!(cold.torrents && cold.domains.is_empty() && cold.streams.is_empty());
        assert_eq!(web.0.load(std::sync::atomic::Ordering::SeqCst), 0);
        // With account right and empty host cache: asks the account for its host list.
        let account = TorBox::new(Arc::clone(&web) as Arc<dyn crate::resolver::web::Web>, "key".into());
        let _ = links.scope_with(true, Some(account)).await;
        assert_eq!(web.0.load(std::sync::atomic::Ordering::SeqCst), 1);
        let _ = std::fs::remove_dir_all(&dir);
    }
}
