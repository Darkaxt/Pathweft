//! A changed proxy reaches the downloads that exist (DL-20). The engine copies the proxy into each download when it is added, so
//! changing the global options alone would leave the others on the old way out while the page says something else.

use crate::rpc_client::{CallError, RpcClient};
use serde_json::{Value, json};
use std::collections::{BTreeMap, HashSet};
use std::path::{Path, PathBuf};
use std::time::Duration;

const PROXY_OPTIONS: [&str; 4] = ["all-proxy", "all-proxy-user", "all-proxy-passwd", "no-proxy"];

type Options = BTreeMap<String, String>;

/// The proxy's part of the engine's options.
fn part(options: &Options) -> Options {
    PROXY_OPTIONS.iter().filter_map(|n| options.get(*n).map(|v| (n.to_string(), v.clone()))).collect()
}

pub struct ProxySync {
    /// What every download has.
    applied: Options,
    /// What they are being given, and the ones that have it.
    target: Options,
    took: HashSet<String>,
    /// Names the one download that is paused here at this moment, so that the next start takes the pause back when the service
    /// ends in between.
    held_file: PathBuf,
    left_paused: Option<String>,
}

impl ProxySync {
    pub fn new(downloads_dir: &Path, engine_options: &Options) -> Self {
        let held_file = downloads_dir.join("proxy-held.txt");
        let left_paused = std::fs::read_to_string(&held_file).ok().map(|g| g.trim().to_string());
        let applied = part(engine_options);
        Self { target: applied.clone(), applied, took: HashSet::new(), held_file, left_paused }
    }

    /// Gives the unfinished downloads the proxy in force when it is another one than they have. What could not be reached is
    /// tried again at the next call.
    pub async fn follow(&mut self, rpc: &RpcClient, engine_options: &Options) -> Result<(), String> {
        if let Some(gid) = self.left_paused.take() {
            self.go_on(rpc, gid).await?;
        }
        let proxy = part(engine_options);
        if proxy == self.applied && proxy == self.target {
            return Ok(());
        }
        if proxy != self.target {
            self.target = proxy;
            self.took.clear();
        }
        // The resting ones first, they take it at once: one that gets the place of a paused download must not start the old way.
        let resting = gids(rpc.tell_waiting_all_keys(&["gid"]).await?);
        for gid in &resting {
            self.give(rpc, gid).await?;
        }
        // The last one first: each goes back to the front, so they end in their old order.
        for gid in gids(rpc.tell_active_keys(&["gid"]).await?).into_iter().rev().filter(|g| !self.took.contains(g)).collect::<Vec<_>>() {
            // Paused for it, which also ends its open connections.
            std::fs::write(&self.held_file, &gid).map_err(|e| format!("the pause could not be noted: {e}"))?;
            if let Err(CallError::Rejected(_)) = rpc.call_checked("aria2.pause", vec![json!(gid)]).await {
                // It ended or was paused meanwhile; the next call sees which.
                let _ = std::fs::remove_file(&self.held_file);
                return Err("a download could not be paused".into());
            }
            let given = match wait_while(rpc, &gid, "active").await {
                Ok(state) if state == "active" => Err("a download did not pause".into()),
                Ok(_) => self.give(rpc, &gid).await,
                Err(e) => Err(e),
            };
            self.go_on(rpc, gid).await?;
            given?;
        }
        // One that was started or paused at this very moment is in neither list with its new options: once more.
        for gid in resting.iter().filter(|g| !self.took.contains(*g)) {
            if matches!(status(rpc, gid).await?.as_str(), "active" | "waiting" | "paused") {
                return Err("a download changed its state meanwhile".into());
            }
        }
        self.applied = self.target.clone();
        self.took.clear();
        Ok(())
    }

    /// One download that does not run at this moment gets the proxy.
    async fn give(&mut self, rpc: &RpcClient, gid: &str) -> Result<(), String> {
        if self.took.contains(gid) {
            return Ok(());
        }
        let changed = rpc.call("aria2.changeOption", vec![json!(gid), json!(self.target)]).await;
        match status(rpc, gid).await?.as_str() {
            // It started meanwhile, perhaps the old way: it is paused with the running ones.
            "active" => Ok(()),
            "waiting" | "paused" => {
                changed?;
                self.took.insert(gid.to_string());
                Ok(())
            }
            _ => Ok(()), // ended or gone
        }
    }

    /// Takes our pause back. Without an answer it stays noted for the next call or the next start.
    async fn go_on(&mut self, rpc: &RpcClient, gid: String) -> Result<(), String> {
        let outcome: Result<(), String> = async {
            let state = wait_while(rpc, &gid, "active").await?;
            // Its files came meanwhile: it is held until they are chosen, and that is no pause of ours (#778).
            let held = matches!(state.as_str(), "paused" | "active") && rpc.tell_status(&gid).await?["pathweftChoose"] == "true";
            if !held && (state == "paused" || state == "active") {
                match rpc.call_checked("aria2.unpause", vec![json!(gid)]).await {
                    Ok(_) => {
                        let _ = rpc.change_position(&gid, 0, "POS_SET").await;
                    }
                    Err(CallError::Rejected(_)) if state == "active" => {} // it was never paused
                    Err(e) => return Err(e.to_string()),
                }
            }
            Ok(())
        }
        .await;
        match outcome {
            Ok(()) => {
                let _ = std::fs::remove_file(&self.held_file);
            }
            Err(_) => self.left_paused = Some(gid),
        }
        outcome
    }
}

fn gids(downloads: Vec<Value>) -> Vec<String> {
    downloads.iter().filter_map(|d| d["gid"].as_str().map(str::to_string)).collect()
}

/// The engine's word for the download's state; empty when it does not know it any more. A paused one whose connections are still
/// being ended counts as active: resumed now, it would go on with them.
async fn status(rpc: &RpcClient, gid: &str) -> Result<String, String> {
    match rpc.call_checked("aria2.tellStatus", vec![json!(gid)]).await {
        Ok(d) if d["stopping"] == "true" => Ok("active".into()),
        Ok(d) => Ok(d["status"].as_str().unwrap_or_default().to_string()),
        Err(CallError::Rejected(_)) => Ok(String::new()),
        Err(CallError::Uncertain(e)) => Err(e),
    }
}

/// Waits up to ten seconds for another state, and gives the last one.
async fn wait_while(rpc: &RpcClient, gid: &str, state: &str) -> Result<String, String> {
    for _ in 0..100 {
        let now = status(rpc, gid).await?;
        if now != state {
            return Ok(now);
        }
        tokio::time::sleep(Duration::from_millis(100)).await;
    }
    Ok(state.to_string())
}
