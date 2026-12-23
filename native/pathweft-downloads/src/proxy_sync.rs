//! A changed proxy reaches the downloads that exist (DL-20). The engine copies the proxy into each download when it is added, so
//! changing the global options alone would leave the others on the old way out while the page says something else.

use crate::rpc_client::RpcClient;
use serde_json::{Value, json};
use std::collections::BTreeMap;
use std::time::Duration;

const PROXY_OPTIONS: [&str; 4] = ["all-proxy", "all-proxy-user", "all-proxy-passwd", "no-proxy"];

/// The proxy's part of the engine's options.
pub fn part(options: &BTreeMap<String, String>) -> BTreeMap<String, String> {
    PROXY_OPTIONS.iter().filter_map(|n| options.get(*n).map(|v| (n.to_string(), v.clone()))).collect()
}

/// Gives every unfinished download the proxy in force. A running one is paused for it, which also ends its open connections, and
/// goes on at once. Ok when every one took it; otherwise it is tried again. `held` names the ones paused here that do not run
/// again yet, so that a pause of ours never stays, whatever fails in between.
pub async fn apply(rpc: &RpcClient, proxy: &BTreeMap<String, String>, held: &mut Vec<String>) -> Result<(), String> {
    let gid = |d: &Value| d["gid"].as_str().map(str::to_string);
    let running: Vec<String> = rpc.tell_active().await?.iter().filter_map(gid).collect();
    let resting: Vec<String> = rpc.tell_waiting_all().await?.iter().filter_map(gid).collect();
    let mut problem = None;
    for g in &running {
        if !held.contains(g) {
            held.push(g.clone()); // also when the answer is lost: the pause may have arrived
        }
        if let Err(e) = rpc.call("aria2.pause", vec![json!(g)]).await {
            problem = Some(e);
        }
    }
    for g in &running {
        for _ in 0..100 {
            match rpc.tell_status(g).await {
                Ok(s) if s["status"] == "active" => tokio::time::sleep(Duration::from_millis(100)).await,
                _ => break,
            }
        }
    }
    for g in running.iter().chain(&resting) {
        let changed = rpc.call("aria2.changeOption", vec![json!(g), json!(proxy)]).await;
        // One that ended meanwhile needs no proxy any more; one that still runs keeps its old connections.
        match (rpc.tell_status(g).await.ok().and_then(|s| s["status"].as_str().map(str::to_string)).as_deref(), changed) {
            (Some("active"), Ok(_)) => problem = Some("a download did not pause".into()),
            (Some("active" | "waiting" | "paused"), Err(e)) => problem = Some(e),
            _ => {}
        }
    }
    let mut left = Vec::new();
    for (at, g) in std::mem::take(held).into_iter().enumerate() {
        match rpc.tell_status(&g).await.map(|s| s["status"].as_str().unwrap_or_default().to_string()).as_deref() {
            Ok("paused") => match rpc.call("aria2.unpause", vec![json!(g)]).await {
                Ok(_) => {
                    let _ = rpc.change_position(&g, at as i64, "POS_SET").await;
                }
                Err(e) => {
                    problem = Some(e);
                    left.push(g);
                }
            },
            // Its pause may still land.
            Ok("active") if problem.is_some() => left.push(g),
            Ok(_) => {}
            Err(e) => {
                // A download the engine no longer knows is gone; without an answer it stays noted.
                if !e.to_ascii_lowercase().contains("not found") {
                    problem = Some(e.clone());
                    left.push(g);
                }
            }
        }
    }
    *held = left;
    problem.map_or(Ok(()), Err)
}
