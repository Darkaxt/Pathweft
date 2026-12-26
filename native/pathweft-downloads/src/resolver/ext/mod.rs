//! JavaScript file-host extension runtime, registry and updater (HOST-01..HOST-05).

pub mod engine;
pub mod load;
mod size_labels;
pub mod update;
#[cfg(test)]
mod tests;

use self::engine::{CallKind, Limits, parse_direct, parse_listing, run_call, run_takes};
use self::load::{DirFingerprint, LoadedHosts, fingerprint, load_all};
use crate::resolver::hosts::{Direct, DirectHooks, Host, Listing, Refusal, on};
use crate::resolver::web::Web;
use async_trait::async_trait;
use serde::Serialize;
use std::collections::{HashMap, HashSet};
use std::path::{Path, PathBuf};
use std::sync::{Arc, LazyLock, Mutex, RwLock};
use url::Url;

/// Leak once per distinct string so `Host::id` and `Host::name` stay `&'static str`.
pub fn intern(s: &str) -> &'static str {
    static POOL: LazyLock<Mutex<HashSet<&'static str>>> = LazyLock::new(Mutex::default);
    let mut pool = POOL.lock().unwrap_or_else(|e| e.into_inner());
    if let Some(&existing) = pool.get(s) {
        return existing;
    }
    let leaked: &'static str = Box::leak(s.to_string().into_boxed_str());
    pool.insert(leaked);
    leaked
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "kebab-case")]
pub enum HostOrigin {
    BuiltIn,
    Folder,
    Update,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "lowercase")]
pub enum HostKind {
    Script,
    Rust,
}

/// Public host entry returned by `pathweft.hosts`.
#[derive(Debug, Clone, Serialize)]
pub struct HostInfo {
    pub id: String,
    pub name: String,
    pub version: u32,
    pub origin: HostOrigin,
    pub kind: HostKind,
    /// How many sites it stands for; 1 for an ordinary host.
    pub sites: usize,
    pub problem: Option<String>,
}

/// A file host backed by a JavaScript extension.
pub struct ExtHost {
    pub id: &'static str,
    pub name: &'static str,
    pub version: u32,
    pub domains: Vec<String>,
    pub names: HashMap<String, String>,
    pub source: String,
    pub libs: Arc<HashMap<String, String>>,
    pub has_takes: bool,
    pub has_direct: bool,
}

#[async_trait]
impl Host for ExtHost {
    fn id(&self) -> &'static str {
        self.id
    }

    fn name(&self) -> &'static str {
        self.name
    }

    fn name_at(&self, url: &Url) -> &'static str {
        let mut host = url.host_str().unwrap_or("");
        while !self.names.is_empty() && !host.is_empty() {
            if let Some(name) = self.names.get(host) {
                return intern(name);
            }
            host = host.split_once('.').map_or("", |(_, rest)| rest);
        }
        self.name
    }

    fn may_ask(&self) -> bool {
        self.has_direct
    }

    fn takes(&self, url: &Url) -> bool {
        let domains: Vec<&str> = self.domains.iter().map(String::as_str).collect();
        if !on(url, &domains) {
            return false;
        }
        if !self.has_takes {
            return true;
        }
        run_takes(&self.source, Arc::clone(&self.libs), url)
    }

    async fn list(&self, web: &dyn Web, url: &Url, password: Option<&str>) -> Result<Listing, Refusal> {
        let val = run_call(
            self.id,
            self.name_at(url),
            &self.source,
            Arc::clone(&self.libs),
            CallKind::List,
            web,
            url,
            password,
            None,
            Limits::default(),
        )
        .await?;
        parse_listing(val)
    }

    async fn direct(&self, web: &dyn Web, page: &Url, password: Option<&str>) -> Result<Direct, Refusal> {
        self.direct_with(web, page, password, None).await
    }

    async fn direct_with(
        &self,
        web: &dyn Web,
        page: &Url,
        password: Option<&str>,
        hooks: Option<Arc<dyn DirectHooks>>,
    ) -> Result<Direct, Refusal> {
        if !self.has_direct {
            return Err(Refusal::Other(format!("{} only lists links", self.name)));
        }
        let val = run_call(
            self.id,
            self.name_at(page),
            &self.source,
            Arc::clone(&self.libs),
            CallKind::Direct,
            web,
            page,
            password,
            hooks,
            Limits::default(),
        )
        .await?;
        parse_direct(val)
    }
}

struct RegistryState {
    data_dir: Option<PathBuf>,
    fp: DirFingerprint,
    loaded: LoadedHosts,
}

/// Live host registry that reloads when files in `<data_dir>/hosts` or `hosts-update` change.
pub struct HostRegistry {
    state: RwLock<RegistryState>,
}

impl HostRegistry {
    pub fn new(data_dir: Option<PathBuf>) -> Self {
        let fp = fingerprint(data_dir.as_deref());
        let loaded = load_all(data_dir.as_deref());
        Self {
            state: RwLock::new(RegistryState { data_dir, fp, loaded }),
        }
    }

    pub fn set_data_dir(&self, dir: PathBuf) {
        let fp = fingerprint(Some(&dir));
        let loaded = load_all(Some(&dir));
        if let Ok(mut s) = self.state.write() {
            s.data_dir = Some(dir);
            s.fp = fp;
            s.loaded = loaded;
        }
    }

    /// Re-scan the host folders if any file's name, mtime or size changed.
    pub fn refresh_if_changed(&self) {
        let (data_dir, old_fp) = {
            let Ok(s) = self.state.read() else { return };
            (s.data_dir.clone(), s.fp.clone())
        };
        let new_fp = fingerprint(data_dir.as_deref());
        if new_fp == old_fp {
            return;
        }
        let loaded = load_all(data_dir.as_deref());
        if let Ok(mut s) = self.state.write() {
            s.fp = new_fp;
            s.loaded = loaded;
        }
    }

    /// Force a reload (e.g. right after `pathweft.updateHosts`).
    pub fn reload(&self) {
        let data_dir = self.state.read().ok().and_then(|s| s.data_dir.clone());
        let fp = fingerprint(data_dir.as_deref());
        let loaded = load_all(data_dir.as_deref());
        if let Ok(mut s) = self.state.write() {
            s.fp = fp;
            s.loaded = loaded;
        }
    }

    pub fn host_by_id(&self, id: &str) -> Option<Arc<dyn Host>> {
        let s = self.state.read().ok()?;
        s.loaded.hosts.iter().find(|h| h.id() == id).cloned()
    }

    pub fn host_for(&self, url: &Url) -> Option<Arc<dyn Host>> {
        let s = self.state.read().ok()?;
        s.loaded.hosts.iter().find(|h| h.takes(url)).cloned()
    }

    pub fn list_info(&self) -> Vec<HostInfo> {
        self.refresh_if_changed();
        self.state
            .read()
            .map(|s| s.loaded.info.clone())
            .unwrap_or_default()
    }
}

static REGISTRY: LazyLock<HostRegistry> = LazyLock::new(|| HostRegistry::new(None));

pub fn registry() -> &'static HostRegistry {
    &REGISTRY
}

pub fn init(data_dir: &Path) {
    REGISTRY.set_data_dir(data_dir.to_path_buf());
}
