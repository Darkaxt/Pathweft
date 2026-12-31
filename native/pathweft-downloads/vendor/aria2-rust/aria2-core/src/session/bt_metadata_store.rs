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

/// Pathweft (#854): `true` for a torrent that is known to be private. Its description may not be readable at the next start.
pub const BT_PRIVATE_KEY: &str = "aria2-rust-private";

/// #733: `select-file` of a link list's torrent is in the numbers of the torrent. Earlier versions saved those of the list, without this.
pub const BT_CHOICE_KEY: &str = "aria2-rust-choice-in-torrent";

/// Interned, immutable BitTorrent metadata bytes paired with their SHA-256 hex digest.
#[derive(Clone, Debug)]
pub struct BtMetadata {
    // Not `Arc<[u8]>`: the table's weak entry would keep the bytes themselves alive after the last download let go of them.
    bytes: Arc<Vec<u8>>,
    sha256: Arc<str>,
}

impl BtMetadata {
    /// Intern `data` in the process-wide weak table and compute its SHA-256 once.
    pub fn from_bytes(data: Vec<u8>) -> Self {
        Self::from(Arc::new(data))
    }

    /// Intern a byte slice in the process-wide weak table.
    pub fn from_slice(data: &[u8]) -> Self {
        let digest = sha256_digest(data);
        let sha256: Arc<str> = Arc::from(hex::encode(digest));
        let bytes = intern_bytes(digest, || Arc::new(data.to_vec()));
        Self { bytes, sha256 }
    }

    /// Return a cheap `Arc` handle to the shared metadata bytes.
    pub fn bytes(&self) -> Arc<Vec<u8>> {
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

impl std::ops::Deref for BtMetadata {
    type Target = [u8];

    fn deref(&self) -> &[u8] {
        &self.bytes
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

impl From<Arc<Vec<u8>>> for BtMetadata {
    fn from(data: Arc<Vec<u8>>) -> Self {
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

fn intern_table() -> &'static Mutex<HashMap<[u8; 32], Weak<Vec<u8>>>> {
    static TABLE: OnceLock<Mutex<HashMap<[u8; 32], Weak<Vec<u8>>>>> = OnceLock::new();
    TABLE.get_or_init(|| Mutex::new(HashMap::new()))
}

fn intern_bytes(digest: [u8; 32], make: impl FnOnce() -> Arc<Vec<u8>>) -> Arc<Vec<u8>> {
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

/// `<session file name><suffix>` beside the session. With the whole name, as `queue.gz` and `queue.txt` are two sessions.
pub(crate) fn beside_session(session_path: &Path, suffix: &str) -> PathBuf {
    let mut name = session_path.file_name().unwrap_or_default().to_os_string();
    name.push(suffix);
    session_path.with_file_name(name)
}

/// Sidecar folder beside `session_path`: `<session file name>-torrents`.
pub fn torrents_dir_for_session(session_path: &Path) -> PathBuf {
    beside_session(session_path, "-torrents")
}

/// What a save keeps of a download's description when the download itself has not taken it in.
#[derive(Clone, Debug)]
pub enum SavedBtMetadata {
    /// The description, held for the next save.
    Here(BtMetadata),
    /// Its file could not be read at the start (held, damaged, drive not there yet). The reference stays in the session, so that the
    /// file is not removed, and the download tries it once more when it begins.
    NotRead {
        sha256: String,
        session_path: PathBuf,
    },
}

/// Outcome of loading a sidecar torrent metadata file by SHA-256 reference.
#[derive(Debug)]
pub enum LoadMetadataOutcome {
    /// Loaded and verified against its SHA-256 digest.
    Loaded(BtMetadata),
    /// The file is missing, held or damaged; keep the ref.
    Unavailable,
    /// The reference string itself is not a valid 64-char lowercase hex SHA-256.
    InvalidRef,
}

/// Length and time of change of a file.
type FileStamp = (u64, Option<std::time::SystemTime>);

fn file_stamp(path: &Path) -> Option<FileStamp> {
    let metadata = std::fs::metadata(path).ok()?;
    Some((metadata.len(), metadata.modified().ok()))
}

/// The description files whose content this process has written or read as right, as they were then.
fn verified_files() -> std::sync::MutexGuard<'static, HashMap<PathBuf, FileStamp>> {
    static FILES: OnceLock<Mutex<HashMap<PathBuf, FileStamp>>> = OnceLock::new();
    FILES
        .get_or_init(|| Mutex::new(HashMap::new()))
        .lock()
        .unwrap_or_else(|poisoned| poisoned.into_inner())
}

fn remember_verified(path: &Path, stamp: Option<FileStamp>) {
    if let Some(stamp) = stamp {
        verified_files().insert(path.to_path_buf(), stamp);
    }
}

/// Whether the file holds `meta`. It is read once in a process and again only after it changed; every further save only looks at it.
fn holds_metadata(target: &Path, meta: &BtMetadata) -> bool {
    let Some(stamp) = file_stamp(target) else {
        return false;
    };
    if stamp.0 != meta.as_slice().len() as u64 {
        return false;
    }
    if verified_files().get(target) == Some(&stamp) {
        return true;
    }
    let right = std::fs::read(target).is_ok_and(|bytes| bytes == meta.as_slice());
    if right {
        remember_verified(target, Some(stamp));
    }
    right
}

/// Ensure the sidecar metadata file for `meta` exists in `torrents_dir`.
///
/// Writes atomically (temp file, `sync_all`, rename) when the target file does
/// not exist or does not hold `meta`.
pub fn write_metadata_file(torrents_dir: &Path, meta: &BtMetadata) -> std::io::Result<()> {
    let target = torrents_dir.join(meta.sha256());
    if holds_metadata(&target, meta) {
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
    })()
    .and_then(|()| std::fs::rename(&tmp_path, &target));
    if let Err(err) = write_res {
        let _ = std::fs::remove_file(&tmp_path);
        return Err(err);
    }
    remember_verified(&target, file_stamp(&target));
    Ok(())
}

/// Load and verify a sidecar torrent metadata file referenced by `sha256`.
///
/// A damaged file stays where it is: the next save of a download that has the
/// description writes it anew, and one that nothing refers to is removed then.
/// Warnings intentionally omit file paths and names.
pub fn load_metadata_from_ref_detailed(session_path: &Path, sha256: &str) -> LoadMetadataOutcome {
    if !is_valid_sha256_hex(sha256) {
        tracing::warn!("Ignoring invalid torrent metadata reference in session");
        return LoadMetadataOutcome::InvalidRef;
    }
    let path = torrents_dir_for_session(session_path).join(sha256);
    let stamp = file_stamp(&path);
    let bytes = match std::fs::read(&path) {
        Ok(bytes) => bytes,
        Err(_) => {
            tracing::warn!(
                "Torrent metadata file is missing or unreadable; entry will continue without it"
            );
            return LoadMetadataOutcome::Unavailable;
        }
    };
    let meta = BtMetadata::from_bytes(bytes);
    if meta.sha256() != sha256 {
        tracing::warn!("Torrent metadata file is damaged; entry will continue without it");
        return LoadMetadataOutcome::Unavailable;
    }
    remember_verified(&path, stamp);
    LoadMetadataOutcome::Loaded(meta)
}

/// Convenience wrapper returning `Some(BtMetadata)` only when loaded and verified.
pub fn load_metadata_from_ref(session_path: &Path, sha256: &str) -> Option<BtMetadata> {
    match load_metadata_from_ref_detailed(session_path, sha256) {
        LoadMetadataOutcome::Loaded(meta) => Some(meta),
        _ => None,
    }
}

/// Returns true if `name` matches our temp file naming `.<64-hex>.<digits>.<8-hex>.tmp`.
fn is_our_temp_file(name: &str) -> bool {
    let Some(rest) = name.strip_prefix('.') else {
        return false;
    };
    let Some(rest) = rest.strip_suffix(".tmp") else {
        return false;
    };
    let mut parts = rest.split('.');
    let (Some(sha), Some(pid), Some(rand_hex), None) =
        (parts.next(), parts.next(), parts.next(), parts.next())
    else {
        return false;
    };
    is_valid_sha256_hex(sha)
        && !pid.is_empty()
        && pid.bytes().all(|b| b.is_ascii_digit())
        && rand_hex.len() == 8
        && rand_hex.bytes().all(|b| matches!(b, b'0'..=b'9' | b'a'..=b'f'))
}

/// Remove sidecar metadata files in `<session>-torrents` that are no longer
/// referenced by the saved session, plus any leftover temp files of our naming.
///
/// Only removes regular files whose name is a 64-character lowercase hex string
/// or our `.<sha>.<pid>.<rand>.tmp` temp naming.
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
        if (is_valid_sha256_hex(name) && !referenced.contains(name)) || is_our_temp_file(name) {
            let _ = std::fs::remove_file(entry.path());
            verified_files().remove(&entry.path());
        }
    }
}

#[cfg(all(test, feature = "bittorrent"))]
#[path = "bt_metadata_store_tests.rs"]
mod tests;
