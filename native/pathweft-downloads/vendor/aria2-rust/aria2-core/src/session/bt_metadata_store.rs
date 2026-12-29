//! Shared in-memory store and sidecar file persistence for BitTorrent metadata.
//!
//! Avoids cloning multi-megabyte `.torrent` blobs in memory and avoids
//! re-encoding them inline into `session.txt` on every save.

use std::collections::{HashMap, HashSet};
use std::io::Write;
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, OnceLock, Weak};

use sha2::{Digest, Sha256};

/// Option key for a sidecar torrent metadata reference (64 lowercase hex SHA-256).
pub const BT_METADATA_REF_KEY: &str = "aria2-rust-bt-metadata-ref";

/// Legacy inline option key for base64-encoded JSON torrent metadata bytes.
pub const BT_METADATA_DATA_KEY: &str = "aria2-rust-bt-metadata-data";

/// Interned, immutable BitTorrent metadata bytes paired with their SHA-256 hex digest.
#[derive(Clone, Debug)]
pub struct BtMetadata {
    bytes: Arc<[u8]>,
    sha256: Arc<str>,
}

impl BtMetadata {
    /// Intern `data` in the process-wide weak table and compute its SHA-256 once.
    pub fn from_bytes(data: Vec<u8>) -> Self {
        let digest = sha256_digest(&data);
        let sha256: Arc<str> = Arc::from(hex::encode(digest));
        let bytes = intern_bytes(digest, || Arc::from(data));
        Self { bytes, sha256 }
    }

    /// Intern a byte slice in the process-wide weak table.
    pub fn from_slice(data: &[u8]) -> Self {
        let digest = sha256_digest(data);
        let sha256: Arc<str> = Arc::from(hex::encode(digest));
        let bytes = intern_bytes(digest, || Arc::from(data));
        Self { bytes, sha256 }
    }

    /// Return a cheap `Arc` handle to the shared metadata bytes.
    pub fn bytes(&self) -> Arc<[u8]> {
        Arc::clone(&self.bytes)
    }

    /// Borrow the underlying metadata bytes.
    pub fn as_slice(&self) -> &[u8] {
        &self.bytes
    }

    /// Lowercase 64-character SHA-256 hex digest of the metadata bytes.
    pub fn sha256(&self) -> &str {
        &self.sha256
    }
}

impl From<Vec<u8>> for BtMetadata {
    fn from(data: Vec<u8>) -> Self {
        Self::from_bytes(data)
    }
}

impl From<&[u8]> for BtMetadata {
    fn from(data: &[u8]) -> Self {
        Self::from_slice(data)
    }
}

impl From<Arc<[u8]>> for BtMetadata {
    fn from(data: Arc<[u8]>) -> Self {
        let digest = sha256_digest(&data);
        let sha256: Arc<str> = Arc::from(hex::encode(digest));
        let bytes = intern_bytes(digest, || data);
        Self { bytes, sha256 }
    }
}

fn sha256_digest(data: &[u8]) -> [u8; 32] {
    let mut hasher = Sha256::new();
    hasher.update(data);
    hasher.finalize().into()
}

fn intern_table() -> &'static Mutex<HashMap<[u8; 32], Weak<[u8]>>> {
    static TABLE: OnceLock<Mutex<HashMap<[u8; 32], Weak<[u8]>>>> = OnceLock::new();
    TABLE.get_or_init(|| Mutex::new(HashMap::new()))
}

fn intern_bytes(digest: [u8; 32], make: impl FnOnce() -> Arc<[u8]>) -> Arc<[u8]> {
    let mut table = intern_table()
        .lock()
        .unwrap_or_else(|poisoned| poisoned.into_inner());
    if let Some(existing) = table.get(&digest).and_then(Weak::upgrade) {
        return existing;
    }
    if table.len() > 64 {
        table.retain(|_, weak| weak.strong_count() > 0);
    }
    let arc = make();
    table.insert(digest, Arc::downgrade(&arc));
    arc
}

/// Returns true if `name` is a 64-character lowercase hexadecimal SHA-256 string.
pub fn is_valid_sha256_hex(name: &str) -> bool {
    name.len() == 64
        && name
            .bytes()
            .all(|b| matches!(b, b'0'..=b'9' | b'a'..=b'f'))
}

/// Sidecar folder beside `session_path`: `<session stem>-torrents`.
pub fn torrents_dir_for_session(session_path: &Path) -> PathBuf {
    let stem = session_path
        .file_stem()
        .and_then(|s| s.to_str())
        .filter(|s| !s.is_empty())
        .unwrap_or("session");
    let dir_name = format!("{stem}-torrents");
    match session_path.parent() {
        Some(parent) if !parent.as_os_str().is_empty() => parent.join(dir_name),
        _ => PathBuf::from(dir_name),
    }
}

/// Ensure the sidecar metadata file for `meta` exists in `torrents_dir`.
///
/// Writes atomically (temp file, `sync_all`, rename) only when the target file
/// does not already exist.
pub fn write_metadata_file(torrents_dir: &Path, meta: &BtMetadata) -> std::io::Result<()> {
    let target = torrents_dir.join(meta.sha256());
    if std::fs::metadata(&target).is_ok() {
        return Ok(());
    }
    std::fs::create_dir_all(torrents_dir)?;
    let tmp_name = format!(
        ".{}.{}.{}.tmp",
        meta.sha256(),
        std::process::id(),
        hex::encode(rand::random::<[u8; 4]>())
    );
    let tmp_path = torrents_dir.join(tmp_name);
    let write_res = (|| -> std::io::Result<()> {
        let mut file = std::fs::File::create(&tmp_path)?;
        file.write_all(meta.as_slice())?;
        file.sync_all()?;
        Ok(())
    })();
    if let Err(err) = write_res {
        let _ = std::fs::remove_file(&tmp_path);
        return Err(err);
    }
    if let Err(err) = std::fs::rename(&tmp_path, &target) {
        let _ = std::fs::remove_file(&tmp_path);
        if std::fs::metadata(&target).is_ok() {
            return Ok(());
        }
        return Err(err);
    }
    Ok(())
}

/// Load and verify a sidecar torrent metadata file referenced by `sha256`.
///
/// Warnings intentionally omit file paths and names.
pub fn load_metadata_from_ref(session_path: &Path, sha256: &str) -> Option<BtMetadata> {
    if !is_valid_sha256_hex(sha256) {
        tracing::warn!("Ignoring invalid torrent metadata reference in session");
        return None;
    }
    let path = torrents_dir_for_session(session_path).join(sha256);
    let bytes = match std::fs::read(&path) {
        Ok(bytes) => bytes,
        Err(_) => {
            tracing::warn!(
                "Torrent metadata file is missing or unreadable; entry will continue without it"
            );
            return None;
        }
    };
    let meta = BtMetadata::from_bytes(bytes);
    if meta.sha256() != sha256 {
        tracing::warn!(
            "Torrent metadata file failed integrity check; entry will continue without it"
        );
        return None;
    }
    Some(meta)
}

/// Remove sidecar metadata files in `<session>-torrents` that are no longer
/// referenced by the saved session.
///
/// Only removes regular files whose name is a 64-character lowercase hex string.
pub fn prune_unreferenced_metadata_files(session_path: &Path, referenced: &HashSet<String>) {
    let dir = torrents_dir_for_session(session_path);
    let Ok(entries) = std::fs::read_dir(&dir) else {
        return;
    };
    for entry in entries.flatten() {
        let Ok(file_type) = entry.file_type() else {
            continue;
        };
        if !file_type.is_file() {
            continue;
        }
        let file_name = entry.file_name();
        let Some(name) = file_name.to_str() else {
            continue;
        };
        if is_valid_sha256_hex(name) && !referenced.contains(name) {
            let _ = std::fs::remove_file(entry.path());
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::request::request_group::{
        DownloadOptions, DownloadResult, DownloadResultCode, DownloadStatus, GroupId, RequestGroup,
    };
    use crate::session::session_serializer::{load_from_file, save_to_file_with_results};
    use std::sync::RwLock;
    use std::time::Instant;
    use tempfile::TempDir;

    fn make_bt_group(gid: u64, meta: Vec<u8>) -> Arc<RwLock<RequestGroup>> {
        let group = RequestGroup::new(
            GroupId::new(gid),
            vec![format!("magnet:?xt=urn:btih:{gid:040x}")],
            DownloadOptions::default(),
        );
        #[cfg(feature = "bittorrent")]
        group.set_bt_metadata_data(meta);
        #[cfg(not(feature = "bittorrent"))]
        let _ = meta;
        Arc::new(RwLock::new(group))
    }

    #[tokio::test]
    async fn thirty_six_downloads_one_12mb_torrent_single_sidecar_and_small_session() {
        let dir = TempDir::new().unwrap();
        let session_path = dir.path().join("session.txt");
        let payload = vec![0xABu8; 12 * 1024 * 1024];

        let groups: Vec<_> = (1..=36u64)
            .map(|i| make_bt_group(i, payload.clone()))
            .collect();

        // All 36 groups share the exact same Arc<[u8]> allocation in memory.
        #[cfg(feature = "bittorrent")]
        {
            let first_ptr = groups[0]
                .read()
                .unwrap()
                .bt_metadata_data()
                .unwrap()
                .as_ptr();
            for g in &groups[1..] {
                assert_eq!(
                    g.read().unwrap().bt_metadata_data().unwrap().as_ptr(),
                    first_ptr
                );
            }
        }

        let t0 = Instant::now();
        save_to_file_with_results(&session_path, &groups, &[])
            .await
            .unwrap();
        let first_save = t0.elapsed();

        let session_size = std::fs::metadata(&session_path).unwrap().len();
        assert!(
            session_size < 1024 * 1024,
            "session.txt must be under 1 MB, got {session_size}"
        );

        let torrents_dir = torrents_dir_for_session(&session_path);
        let sidecar_files: Vec<_> = std::fs::read_dir(&torrents_dir)
            .unwrap()
            .filter_map(|e| e.ok())
            .collect();
        assert_eq!(sidecar_files.len(), 1);
        let sidecar_path = sidecar_files[0].path();
        let sidecar_size = std::fs::metadata(&sidecar_path).unwrap().len();
        assert_eq!(sidecar_size, payload.len() as u64);
        let mtime1 = std::fs::metadata(&sidecar_path).unwrap().modified().unwrap();

        // Second save must not rewrite the sidecar file.
        std::thread::sleep(std::time::Duration::from_millis(20));
        let t1 = Instant::now();
        save_to_file_with_results(&session_path, &groups, &[])
            .await
            .unwrap();
        let second_save = t1.elapsed();
        let mtime2 = std::fs::metadata(&sidecar_path).unwrap().modified().unwrap();
        assert_eq!(mtime1, mtime2, "second save must not rewrite sidecar");

        eprintln!(
            "issue-732-bench: session_size={session_size}B sidecar_size={sidecar_size}B first_save={first_save:?} second_save={second_save:?}"
        );
    }

    #[tokio::test]
    async fn roundtrip_ref_missing_damaged_two_same_infohash_prune_and_stopped() {
        let dir = TempDir::new().unwrap();
        let session_path = dir.path().join("session.txt");

        let meta_a = b"d8:announce15:http://a.test/14:infod4:name1:a12:piece lengthi16384e6:pieces20:01234567890123456789ee".to_vec();
        let meta_b = b"d8:announce15:http://b.test/24:infod4:name1:a12:piece lengthi16384e6:pieces20:01234567890123456789ee".to_vec();

        let g1 = make_bt_group(1, meta_a.clone());
        let g2 = make_bt_group(2, meta_b.clone());

        // Stopped result with force-save=true and metadata.
        let mut stopped = DownloadResult::new(
            GroupId::new(3),
            DownloadStatus::Complete,
            DownloadResultCode::Finished,
        );
        stopped.set_option_snapshot(Some(std::collections::HashMap::from([(
            "force-save".to_string(),
            serde_json::Value::String("true".to_string()),
        )])));
        let g3 = make_bt_group(3, meta_a.clone());
        stopped.fill_from_group(&g3.read().unwrap());
        stopped.files.push(crate::request::request_group::FileEntry {
            index: 1,
            path: "a".to_string(),
            length: 1,
            completed_length: 1,
            selected: true,
            uris: vec![crate::request::request_group::UriStatus {
                uri: "magnet:?xt=urn:btih:0000000000000000000000000000000000000003".to_string(),
                status: "used".to_string(),
            }],
        });

        save_to_file_with_results(&session_path, &[g1.clone(), g2.clone()], &[stopped])
            .await
            .unwrap();

        let entries = load_from_file(&session_path).await.unwrap();
        assert_eq!(entries.len(), 3);
        let ref1 = entries[0].options.get(BT_METADATA_REF_KEY).unwrap().clone();
        let ref2 = entries[1].options.get(BT_METADATA_REF_KEY).unwrap().clone();
        let ref3 = entries[2].options.get(BT_METADATA_REF_KEY).unwrap().clone();
        assert_ne!(ref1, ref2, "different trackers must have distinct SHA-256 refs");
        assert_eq!(ref1, ref3, "stopped result shares ref with active group");

        // Load valid ref.
        let loaded_a = load_metadata_from_ref(&session_path, &ref1).unwrap();
        assert_eq!(loaded_a.as_slice(), meta_a.as_slice());

        // Damaged file returns None.
        let torrents_dir = torrents_dir_for_session(&session_path);
        std::fs::write(torrents_dir.join(&ref2), b"corrupted").unwrap();
        assert!(load_metadata_from_ref(&session_path, &ref2).is_none());

        // Missing file returns None.
        std::fs::remove_file(torrents_dir.join(&ref2)).unwrap();
        assert!(load_metadata_from_ref(&session_path, &ref2).is_none());

        // Non-matching filename in torrents_dir must not be pruned.
        let foreign = torrents_dir.join("notes.txt");
        std::fs::write(&foreign, b"keep").unwrap();

        // Save only g1 -> ref2 (if recreated) is pruned, foreign stays.
        std::fs::write(torrents_dir.join(&ref2), &meta_b).unwrap();
        save_to_file_with_results(&session_path, &[g1], &[])
            .await
            .unwrap();
        assert!(torrents_dir.join(&ref1).exists());
        assert!(!torrents_dir.join(&ref2).exists());
        assert!(foreign.exists());
    }

    #[tokio::test]
    async fn sidecar_write_failure_falls_back_to_inline_metadata() {
        let dir = TempDir::new().unwrap();
        let session_path = dir.path().join("session.txt");
        // Block sidecar directory creation by placing a regular file at its path.
        let torrents_dir = torrents_dir_for_session(&session_path);
        std::fs::write(&torrents_dir, b"not a dir").unwrap();

        let meta = b"fallback-torrent-bytes".to_vec();
        let g1 = make_bt_group(10, meta);
        save_to_file_with_results(&session_path, &[g1], &[])
            .await
            .unwrap();

        let entries = load_from_file(&session_path).await.unwrap();
        assert_eq!(entries.len(), 1);
        assert!(entries[0].options.get(BT_METADATA_REF_KEY).is_none());
        assert!(entries[0].options.get(BT_METADATA_DATA_KEY).is_some());
    }
}
