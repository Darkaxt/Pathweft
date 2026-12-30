//! Service-side download module interface and runner (DL-07).

pub mod byparr;
pub mod site_auth;

use crate::rpc_client::RpcClient;
use crate::settings::Settings;
use async_trait::async_trait;
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::collections::BTreeMap;
use std::path::{Path, PathBuf};
use std::sync::{Arc, RwLock};
use std::time::Duration;
use tokio::sync::watch;

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct ModuleNote {
    pub module: String,
    pub note: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub replaces: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub url: Option<String>,
}

/// Failed downloads present when Byparr was accepted as On (at service start or when the setting
/// changes): they are never retried. The reconciler fills it before it publishes the On setting.
pub type FailedBaseline = Arc<std::sync::Mutex<Vec<String>>>;

/// The GIDs of every failed download right now.
pub async fn snapshot_failed(rpc: &RpcClient) -> Result<Vec<String>, String> {
    Ok(rpc
        .tell_stopped_all_keys(&["gid", "status"])
        .await?
        .iter()
        .filter(|item| item.get("status").and_then(Value::as_str) == Some("error"))
        .filter_map(|item| item.get("gid").and_then(Value::as_str).map(str::to_string))
        .collect())
}

pub struct ModuleContext<'a> {
    pub rpc: &'a RpcClient,
    pub settings: &'a Settings,
    pub shared_settings: &'a Arc<RwLock<Settings>>,
    pub shutdown_rx: &'a watch::Receiver<bool>,
    pub notes: &'a mut BTreeMap<String, ModuleNote>,
    pub modules_json_path: &'a Path,
    pub failed_baseline: &'a FailedBaseline,
    pub owned: &'a OwnedGids,
}

/// The downloads links.rs looks after (DL-16): Byparr leaves them alone.
pub type OwnedGids = Arc<RwLock<std::collections::HashSet<String>>>;

impl ModuleContext<'_> {
    /// Write modules.json now (#230: a module reserves its retry identity durably before it
    /// acts, so a crash or restart cannot lead to a second retry).
    pub fn persist(&self) -> Result<(), String> {
        write_json_atomic(self.modules_json_path, &*self.notes)
    }
}

#[async_trait]
pub trait DownloadModule: Send + Sync {
    fn name(&self) -> &'static str;
    fn restore(&mut self, _notes: &BTreeMap<String, ModuleNote>) {}
    async fn poll(&mut self, ctx: &mut ModuleContext<'_>);
}

pub struct ModuleRunner {
    modules: Vec<Box<dyn DownloadModule>>,
    notes: BTreeMap<String, ModuleNote>,
    modules_json_path: PathBuf,
    last_stat_signature: Option<String>,
}

impl ModuleRunner {
    pub fn new(downloads_dir: &Path, mut modules: Vec<Box<dyn DownloadModule>>) -> Self {
        let modules_json_path = downloads_dir.join("modules.json");
        let mut notes = load_notes(&modules_json_path);
        // Notes of versions before 1.1.288 may hold a sign-in that was typed into a link.
        let typed: Vec<&mut String> = notes.values_mut().filter_map(|n| n.url.as_mut()).filter(|u| crate::resolver::text::signed_in(u)).collect();
        if !typed.is_empty() {
            typed.into_iter().for_each(|u| *u = crate::resolver::text::without_sign_in(u));
            let _ = write_json_atomic(&modules_json_path, &notes);
        }
        for module in &mut modules {
            module.restore(&notes);
        }
        Self {
            modules,
            notes,
            modules_json_path,
            last_stat_signature: None,
        }
    }

    pub async fn run(
        mut self,
        rpc: RpcClient,
        shared_settings: Arc<RwLock<Settings>>,
        failed_baseline: FailedBaseline,
        owned: OwnedGids,
        mut shutdown_rx: watch::Receiver<bool>,
    ) {
        let mut interval = tokio::time::interval(Duration::from_secs(2));
        interval.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);

        loop {
            tokio::select! {
                _ = shutdown_rx.changed() => {
                    if *shutdown_rx.borrow() {
                        break;
                    }
                }
                _ = interval.tick() => {
                    self.maybe_save_session_on_state_change(&rpc).await;
                    let settings_snapshot = shared_settings
                        .read()
                        .map(|guard| guard.clone())
                        .unwrap_or_default();
                    let before = self.notes.clone();
                    let mut ctx = ModuleContext {
                        rpc: &rpc,
                        settings: &settings_snapshot,
                        shared_settings: &shared_settings,
                        shutdown_rx: &shutdown_rx,
                        notes: &mut self.notes,
                        modules_json_path: &self.modules_json_path,
                        failed_baseline: &failed_baseline,
                        owned: &owned,
                    };
                    for module in &mut self.modules {
                        module.poll(&mut ctx).await;
                    }
                    if self.notes != before {
                        let _ = write_json_atomic(&self.modules_json_path, &self.notes);
                    }
                }
            }
        }
    }

    /// Persist session promptly when download queue counts change (#223).
    async fn maybe_save_session_on_state_change(&mut self, rpc: &RpcClient) {
        let Ok(stat) = rpc.get_global_stat().await else {
            return;
        };
        let sig = format!(
            "{}:{}:{}",
            stat.get("numActive").and_then(Value::as_str).unwrap_or(""),
            stat.get("numWaiting").and_then(Value::as_str).unwrap_or(""),
            stat.get("numStopped").and_then(Value::as_str).unwrap_or(""),
        );
        if self.last_stat_signature.as_deref() != Some(sig.as_str()) {
            let had_prev = self.last_stat_signature.is_some();
            self.last_stat_signature = Some(sig);
            if had_prev {
                let _ = rpc.save_session().await;
            }
        }
    }
}

/// Keep all per-download options of `old_opts` that differ from `global_opts` (plus `dir`, `out`,
/// `follow-torrent`, `follow-metalink` when set), excluding `gid`, `pause`, every `*-passwd`, and
/// every proxy option (DL-26, DL-21, DL-07, DL-16).
pub fn preserved_download_options(
    old_opts: &BTreeMap<String, Value>,
    global_opts: &BTreeMap<String, Value>,
) -> serde_json::Map<String, Value> {
    let mut out = serde_json::Map::new();
    for (k, v) in old_opts {
        if matches!(
            k.as_str(),
            "gid" | "pause" | "pathweft-choose" | "pathweft-reuse-metadata"
        )
            || k.ends_with("-passwd")
            || k.contains("proxy")
            || v.is_null()
        {
            continue;
        }
        let always_keep = matches!(k.as_str(), "dir" | "out" | "follow-torrent" | "follow-metalink");
        if always_keep {
            if v.as_str().is_none_or(|s| !s.is_empty()) {
                out.insert(k.clone(), v.clone());
            }
            continue;
        }
        if global_opts.get(k) != Some(v) {
            out.insert(k.clone(), v.clone());
        }
    }
    out
}

fn open_sign_in(n: &ModuleNote) -> bool {
    n.module == "site_auth" && n.url.is_some()
}

/// The rows a site sign-in was reserved for, or whose answer was lost, when the service stopped.
pub fn open_sign_ins(downloads_dir: &Path) -> Vec<String> {
    load_notes(&downloads_dir.join("modules.json")).into_iter().filter(|(_, n)| open_sign_in(n)).map(|(gid, _)| gid).collect()
}

/// Those of them that go on under another id: that one comes back without its password, so its next refusal is signed in again (#501).
/// Any other reservation stays, and all of Byparr's do: it tries a link once (#503).
pub fn drop_answered(downloads_dir: &Path, moved: &std::collections::HashSet<String>) {
    let file = downloads_dir.join("modules.json");
    let mut notes = load_notes(&file);
    let before = notes.len();
    notes.retain(|gid, n| !(open_sign_in(n) && moved.contains(gid)));
    if notes.len() < before {
        if let Err(e) = write_json_atomic(&file, &notes) {
            tracing::warn!("{e}");
        }
    }
}

fn load_notes(path: &Path) -> BTreeMap<String, ModuleNote> {
    let Ok(raw) = std::fs::read_to_string(path) else {
        return BTreeMap::new();
    };
    serde_json::from_str(&raw).unwrap_or_default()
}

/// Write a JSON value atomically: a temp file, then a rename that replaces the target
/// (std::fs::rename replaces an existing file on Windows), never deleting it first.
pub fn write_json_atomic<T: Serialize>(path: &Path, value: &T) -> Result<(), String> {
    let tmp = path.with_extension(format!("json.{}.tmp", std::process::id()));
    let data = serde_json::to_vec_pretty(value)
        .map_err(|e| format!("failed to serialize JSON for {}: {e}", path.display()))?;
    std::fs::write(&tmp, &data)
        .map_err(|e| format!("failed to write {}: {e}", tmp.display()))?;
    if let Err(e) = std::fs::rename(&tmp, path) {
        let _ = std::fs::remove_file(&tmp);
        return Err(format!("failed to replace {}: {e}", path.display()));
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn preserved_download_options_drops_internal_options() {
        let mut old = BTreeMap::new();
        old.insert("gid".into(), Value::String("0000000000000001".into()));
        old.insert("pause".into(), Value::String("true".into()));
        old.insert("pathweft-choose".into(), Value::String("true".into()));
        old.insert(
            "pathweft-reuse-metadata".into(),
            Value::String("0000000000000002".into()),
        );
        old.insert("dir".into(), Value::String("/downloads".into()));
        let global = BTreeMap::new();

        let kept = preserved_download_options(&old, &global);
        assert!(!kept.contains_key("gid"));
        assert!(!kept.contains_key("pause"));
        assert!(!kept.contains_key("pathweft-choose"));
        assert!(!kept.contains_key("pathweft-reuse-metadata"));
        assert_eq!(kept.get("dir").and_then(Value::as_str), Some("/downloads"));
    }
}
