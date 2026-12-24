//! Verified HTTPS updates for file-host extensions (HOST-03).
//! Downloads `index.json` and any changed files into a temporary directory, verifies every
//! SHA-256 hash before writing, and swaps `<data_dir>/hosts-update` atomically.

use super::load::{built_in_file, built_in_revision, revision};
use crate::resolver::web::{Req, Web};
use serde::Deserialize;
use sha2::{Digest, Sha256};
use std::path::Path;

pub const HOSTS_UPDATE_BASE: &str =
    "https://raw.githubusercontent.com/Darkaxt/Pathweft/main/native/pathweft-downloads/hosts/";

#[derive(Debug, Deserialize)]
struct Index {
    files: Vec<IndexFile>,
}

#[derive(Debug, Deserialize)]
struct IndexFile {
    path: String,
    sha256: String,
}

#[derive(Debug, Clone, Default)]
pub struct UpdateSummary {
    pub updated: usize,
    pub total: usize,
}

/// Only `[a-z0-9-]+\.js`, optionally below `lib/`.
pub fn is_valid_rel_path(path: &str) -> bool {
    let name = path.strip_prefix("lib/").unwrap_or(path);
    let Some(stem) = name.strip_suffix(".js") else { return false };
    !stem.is_empty()
        && stem
            .bytes()
            .all(|b| b.is_ascii_lowercase() || b.is_ascii_digit() || b == b'-')
}

fn sha256_hex(bytes: &[u8]) -> String {
    hex::encode(Sha256::digest(bytes))
}

/// How many files are fetched at the same time: one after another, 170 files took 40 s.
const AT_ONCE: usize = 8;

async fn fetch(web: &dyn Web, url: String, path: String, expected: String) -> Result<(String, Vec<u8>), String> {
    let resp = web.send(Req::get(url)).await.map_err(|e| format!("Could not download {path}: {e}"))?;
    if !resp.ok() {
        return Err(format!("{path} answered HTTP {}", resp.status));
    }
    if sha256_hex(&resp.body) != expected {
        return Err(format!("Hash mismatch for {path}"));
    }
    Ok((path, resp.body))
}

/// Folders an update left behind when the service was ended in the middle of it.
fn clear_leftovers(data_dir: &Path) {
    let old = |e: &std::fs::DirEntry| e.metadata().and_then(|m| m.modified()).is_ok_and(|t| t.elapsed().is_ok_and(|d| d.as_secs() > 3600));
    for e in std::fs::read_dir(data_dir).into_iter().flatten().flatten() {
        let name = e.file_name();
        let name = name.to_string_lossy();
        if (name.starts_with("hosts-update.tmp-") || name.starts_with("hosts-update.bak-")) && old(&e) {
            let _ = std::fs::remove_dir_all(e.path());
        }
    }
}

/// Download and verify updated host scripts into `<data_dir>/hosts-update`.
pub async fn update_hosts(
    web: &dyn Web,
    data_dir: &Path,
    base_url: &str,
) -> Result<UpdateSummary, String> {
    let base = base_url.trim_end_matches('/');
    let index_resp = web
        .send(Req::get(format!("{base}/index.json")))
        .await
        .map_err(|e| format!("Could not reach host updates: {e}"))?;
    if !index_resp.ok() {
        return Err(format!("Host updates answered HTTP {}", index_resp.status));
    }
    let index: Index = serde_json::from_slice(&index_resp.body)
        .map_err(|_| "Host updates index.json could not be read".to_string())?;

    let target_dir = data_dir.join("hosts-update");
    let there = std::fs::read(target_dir.join("index.json")).map_or(0, |b| revision(&b)).max(built_in_revision());
    if revision(&index_resp.body) <= there {
        return Ok(UpdateSummary { updated: 0, total: index.files.len() });
    }
    let mut staged: Vec<(String, Vec<u8>)> = Vec::with_capacity(index.files.len());
    let mut missing: Vec<(String, String)> = Vec::new();

    for entry in &index.files {
        if !is_valid_rel_path(&entry.path) {
            return Err(format!("Refused invalid path in index.json: {}", entry.path));
        }
        let expected = entry.sha256.trim().to_ascii_lowercase();
        if expected.len() != 64 || !expected.bytes().all(|b| b.is_ascii_hexdigit()) {
            return Err(format!("Refused invalid hash for {}", entry.path));
        }

        // A file of the earlier update, or one built into this service, is used again when its hash matches.
        let earlier = std::fs::read(target_dir.join(&entry.path)).ok();
        let known = [earlier.as_deref(), built_in_file(&entry.path)].into_iter().flatten().find(|b| sha256_hex(b) == expected).map(<[u8]>::to_vec);
        match known {
            Some(bytes) => staged.push((entry.path.clone(), bytes)),
            None => missing.push((entry.path.clone(), expected)),
        }
    }

    let updated = missing.len();
    for some in missing.chunks(AT_ONCE) {
        let asked: Vec<_> = some.iter().map(|(path, hash)| fetch(web, format!("{base}/{path}"), path.clone(), hash.clone())).collect();
        for file in futures::future::join_all(asked).await {
            staged.push(file?);
        }
    }

    let total = staged.len();
    staged.push(("index.json".into(), index_resp.body));

    // Write every verified file into a temporary directory, then swap into `hosts-update`.
    clear_leftovers(data_dir);
    let nonce = hex::encode(rand::random::<[u8; 6]>());
    let tmp_dir = data_dir.join(format!("hosts-update.tmp-{nonce}"));
    let bak_dir = data_dir.join(format!("hosts-update.bak-{nonce}"));
    std::fs::create_dir_all(&tmp_dir)
        .map_err(|e| format!("Could not create temp update folder: {e}"))?;

    for (rel, bytes) in &staged {
        let dest = tmp_dir.join(rel);
        if let Some(parent) = dest.parent() {
            if let Err(e) = std::fs::create_dir_all(parent) {
                let _ = std::fs::remove_dir_all(&tmp_dir);
                return Err(format!("Could not create folder for {rel}: {e}"));
            }
        }
        if let Err(e) = std::fs::write(&dest, bytes) {
            let _ = std::fs::remove_dir_all(&tmp_dir);
            return Err(format!("Could not write {rel}: {e}"));
        }
    }

    let had_old = target_dir.exists();
    if had_old {
        if let Err(e) = std::fs::rename(&target_dir, &bak_dir) {
            let _ = std::fs::remove_dir_all(&tmp_dir);
            return Err(format!("Could not replace earlier host updates: {e}"));
        }
    }
    if let Err(e) = std::fs::rename(&tmp_dir, &target_dir) {
        let _ = std::fs::remove_dir_all(&tmp_dir);
        if had_old {
            let _ = std::fs::rename(&bak_dir, &target_dir);
        }
        return Err(format!("Could not activate host updates: {e}"));
    }
    if had_old {
        let _ = std::fs::remove_dir_all(&bak_dir);
    }

    Ok(UpdateSummary { updated, total })
}
