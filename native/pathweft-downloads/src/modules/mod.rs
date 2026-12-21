//! Service-side download module interface and runner (DL-07).

pub mod byparr;

use crate::rpc_client::RpcClient;
use crate::settings::Settings;
use async_trait::async_trait;
use serde::{Deserialize, Serialize};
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
}

pub struct ModuleContext<'a> {
    pub rpc: &'a RpcClient,
    pub settings: &'a Settings,
    pub notes: &'a mut BTreeMap<String, ModuleNote>,
}

#[async_trait]
pub trait DownloadModule: Send + Sync {
    fn name(&self) -> &'static str;
    async fn poll(&mut self, ctx: &mut ModuleContext<'_>);
}

pub struct ModuleRunner {
    modules: Vec<Box<dyn DownloadModule>>,
    notes: BTreeMap<String, ModuleNote>,
    modules_json_path: PathBuf,
}

impl ModuleRunner {
    pub fn new(downloads_dir: &Path, modules: Vec<Box<dyn DownloadModule>>) -> Self {
        Self {
            modules,
            notes: BTreeMap::new(),
            modules_json_path: downloads_dir.join("modules.json"),
        }
    }

    pub async fn run(
        mut self,
        rpc: RpcClient,
        shared_settings: Arc<RwLock<Settings>>,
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
                    let settings_snapshot = shared_settings
                        .read()
                        .map(|guard| guard.clone())
                        .unwrap_or_default();
                    let before = self.notes.clone();
                    let mut ctx = ModuleContext {
                        rpc: &rpc,
                        settings: &settings_snapshot,
                        notes: &mut self.notes,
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
}

/// Write a JSON value atomically via temp file + rename.
pub fn write_json_atomic<T: Serialize>(path: &Path, value: &T) -> Result<(), String> {
    let tmp = path.with_extension("json.tmp");
    let data = serde_json::to_vec_pretty(value)
        .map_err(|e| format!("failed to serialize JSON for {}: {e}", path.display()))?;
    std::fs::write(&tmp, &data)
        .map_err(|e| format!("failed to write {}: {e}", tmp.display()))?;
    if path.exists() {
        let _ = std::fs::remove_file(path);
    }
    std::fs::rename(&tmp, path)
        .map_err(|e| format!("failed to rename {} to {}: {e}", tmp.display(), path.display()))?;
    Ok(())
}
