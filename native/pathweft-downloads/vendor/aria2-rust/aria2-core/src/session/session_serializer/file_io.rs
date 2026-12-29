//! File I/O operations for session persistence
//!
//! Provides async functions for loading and saving session files
//! using atomic write patterns for data integrity.

use std::borrow::Cow;
use std::collections::HashMap;
use std::ffi::OsStr;
use std::io::{Read, Write};
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, OnceLock};

use flate2::Compression;
use flate2::read::GzDecoder;
use flate2::write::GzEncoder;

use crate::error::{Aria2Error, Result};
use crate::request::request_group::RequestGroup;

use super::SessionEntry;
use super::deserialization::deserialize;
use super::serialize::{SessionPart, group_parts, result_parts, serialize_parts_to_sidecar};
use crate::request::request_group::DownloadResult;
use crate::request::request_group_man::RequestGroupMan;
use crate::session::bt_metadata_store::{
    BT_METADATA_REF_KEY, beside_session, prune_unreferenced_metadata_files, torrents_dir_for_session,
};

/// One name for a session, however its path is written. By its folder, as the file itself is not there before the first save.
fn session_key(path: &Path) -> PathBuf {
    let folder = match path.parent() {
        Some(parent) if !parent.as_os_str().is_empty() => parent,
        _ => Path::new("."),
    };
    std::fs::canonicalize(folder)
        .unwrap_or_else(|_| folder.to_path_buf())
        .join(path.file_name().unwrap_or_default())
}

pub(super) fn same_session(a: &Path, b: &Path) -> bool {
    session_key(a) == session_key(b)
}

pub(super) fn session_save_lock(path: &Path) -> Arc<tokio::sync::Mutex<()>> {
    static LOCKS: OnceLock<Mutex<HashMap<PathBuf, Arc<tokio::sync::Mutex<()>>>>> = OnceLock::new();
    let mut map = LOCKS
        .get_or_init(|| Mutex::new(HashMap::new()))
        .lock()
        .unwrap_or_else(|poisoned| poisoned.into_inner());
    Arc::clone(
        map.entry(session_key(path))
            .or_insert_with(|| Arc::new(tokio::sync::Mutex::new(()))),
    )
}

/// Loads and deserializes session entries from a file
///
/// Reads the specified session file and parses its contents into
/// a vector of SessionEntry objects using atomic read operations.
///
/// # Arguments
///
/// * `path` - Path to the session file to load
///
/// # Returns
///
/// Result containing a Vec of SessionEntry objects or an IO error
///
/// # Errors
///
/// Returns an error if:
/// - The file cannot be read (permission denied, not found, etc.)
/// - The file contains invalid UTF-8
///
/// # Example
///
/// ```rust,no_run
/// use aria2_core::session::session_serializer::load_from_file;
/// use std::path::Path;
///
/// #[tokio::main]
/// async fn main() {
///     let path = Path::new("aria2.session");
///     let _entries = load_from_file(path).await.unwrap();
/// }
/// ```
pub async fn load_from_file(path: &Path) -> Result<Vec<SessionEntry>> {
    let bytes = tokio::fs::read(path).await.map_err(|e| {
        Aria2Error::Io(format!(
            "Failed to read session file {}: {}",
            path.display(),
            e
        ))
    })?;
    load_from_bytes(path, &bytes)
}

/// The entries of a session file that was read already. Pathweft (#481): an error is damage, never a file that is held for a moment.
pub fn load_from_bytes(path: &Path, bytes: &[u8]) -> Result<Vec<SessionEntry>> {
    deserialize(&decode_session_content(path, bytes)?)
}

/// Saves multiple RequestGroups to a session file using atomic write
///
/// Serializes all provided RequestGroups and writes them to the specified
/// file using an atomic write pattern (write to temp file + rename).
/// This ensures session file integrity even if the process crashes during write.
///
/// # Arguments
///
/// * `path` - Target path for the session file
/// * `groups` - Slice of `Arc<std::sync::RwLock<RequestGroup>>` references to serialize
///
/// # Returns
///
/// Result indicating success or an IO error
///
/// # Atomic Write Strategy
///
/// 1. Serialize all groups to memory
/// 2. Write to `{path}.sess.tmp` temporary file
/// 3. Rename temp file to target path (atomic on most filesystems)
///
/// # Errors
///
/// Returns an error if:
/// - Temporary file cannot be written
/// - Rename operation fails
///
/// # Example
///
/// ```rust,no_run
/// use aria2_core::session::session_serializer::save_to_file;
/// use std::path::Path;
/// use std::sync::Arc;
/// use std::sync::RwLock;
///
/// #[tokio::main]
/// async fn main() {
///     let path = Path::new("aria2.session");
///     let groups: Vec<Arc<RwLock<aria2_core::request::request_group::RequestGroup>>> = vec![];
///     save_to_file(path, &groups).await.unwrap();
/// }
/// ```
pub async fn save_to_file(
    path: &Path,
    groups: &[Arc<std::sync::RwLock<RequestGroup>>],
) -> Result<()> {
    save_to_file_with_results(path, groups, &[]).await
}

/// Saves groups and eligible stopped results to a session file.
///
/// Stopped results are filtered by the serializer's aria2-compatible save
/// policy (`force-save`, `save-not-found`, and resumable in-progress results).
pub async fn save_to_file_with_results(
    path: &Path,
    groups: &[Arc<std::sync::RwLock<RequestGroup>>],
    results: &[DownloadResult],
) -> Result<()> {
    save_parts(path, || {
        let mut parts = group_parts(groups);
        parts.extend(result_parts(results));
        parts
    })
    .await
    .map(|_| ())
}

/// Saves all that `man` holds and returns how many entries that are.
pub(crate) async fn save_manager(path: &Path, man: &RequestGroupMan) -> Result<usize> {
    save_parts(path, || {
        let mut parts = group_parts(&man.list_groups());
        parts.extend(man.with_stopped_results(result_parts));
        parts
    })
    .await
}

/// Saves what `list` gives, once it is this save's turn: a list from before the wait could replace a newer one, and the descriptions
/// that only the newer one refers to would be removed.
pub(crate) async fn save_parts(
    path: &Path,
    list: impl FnOnce() -> Vec<SessionPart> + Send,
) -> Result<usize> {
    let lock = session_save_lock(path);
    let _guard = lock.lock().await;
    let parts = list();
    let count = parts.len();
    let (text, referenced) = serialize_parts_to_sidecar(path, parts)?;
    replace_session_file(path, &encode_session_content(path, &text)?).await?;
    prune_unreferenced_metadata_files(path, &referenced);
    Ok(count)
}

/// Puts `content` in the place of the session. It is on the disk before the old session goes, as the descriptions that only the old
/// one needs are removed right after; when it cannot be written (full disk), the old session stays and no half file is left.
async fn replace_session_file(path: &Path, content: &[u8]) -> Result<()> {
    use tokio::io::AsyncWriteExt;

    let tmp_path = beside_session(path, ".sess.tmp");
    let written = async {
        let mut file = tokio::fs::File::create(&tmp_path).await?;
        file.write_all(content).await?;
        // An error of the last write is only told by the flush.
        file.flush().await?;
        file.sync_all().await
    }
    .await
    .map_err(|e| {
        Aria2Error::Io(format!(
            "Failed to write session temp file {}: {}",
            tmp_path.display(),
            e
        ))
    });
    let replaced = match written {
        Ok(()) => tokio::fs::rename(&tmp_path, path).await.map_err(|e| {
            Aria2Error::Io(format!(
                "Failed to rename session file {}: {}",
                path.display(),
                e
            ))
        }),
        Err(error) => Err(error),
    };
    if replaced.is_err() {
        let _ = tokio::fs::remove_file(&tmp_path).await;
    } else {
        // Versions before this one named it without the extension; what a crash of theirs left can be as large as a whole session.
        let old_name = path.with_extension("sess.tmp");
        if std::fs::symlink_metadata(&old_name).is_ok_and(|file| file.is_file()) {
            let _ = tokio::fs::remove_file(&old_name).await;
        }
    }
    replaced
}

/// Saves pre-serialized SessionEntry list directly to file (bypasses RequestGroup conversion)
///
/// Useful when you already have SessionEntry objects and want to save them
/// without converting through RequestGroup. Uses atomic write pattern for safety.
///
/// # Arguments
///
/// * `path` - Target path for the session file
/// * `entries` - Slice of SessionEntry objects to serialize and save
///
/// # Returns
///
/// Result indicating success or an IO error
///
/// # When to Use
///
/// - Testing session persistence without full RequestGroup setup
/// - Migrating sessions from another source
/// - Manual session manipulation tools
///
/// # Atomic Write Strategy
///
/// Same as [`save_to_file()`]: write to `.sess.tmp` then rename atomically.
///
/// # Torrent descriptions
///
/// Pathweft: an entry goes into the file as it is. No description file is
/// written or removed here, and an entry that refers to one that is not beside
/// this session is refused, unless the session refers to it already. The
/// service does not call it.
///
/// # Example
///
/// ```rust,no_run
/// use aria2_core::session::session_entry::SessionEntry;
/// use aria2_core::session::session_serializer::save_to_file_with_entries;
/// use std::path::Path;
///
/// #[tokio::main]
/// async fn main() {
///     let path = Path::new("custom.session");
///     let entries = vec![
///         SessionEntry::new(1, vec!["http://example.com/f".to_string()]),
///     ];
///     save_to_file_with_entries(path, &entries).await.unwrap();
/// }
/// ```
pub async fn save_to_file_with_entries(path: &Path, entries: &[SessionEntry]) -> Result<()> {
    let lock = session_save_lock(path);
    let _guard = lock.lock().await;
    refuse_dangling_references(path, entries).await?;
    let mut text = String::new();
    for entry in entries {
        text.push_str(&entry.serialize());
        text.push('\n');
    }
    replace_session_file(path, &encode_session_content(path, &text)?).await
}

async fn refuse_dangling_references(path: &Path, entries: &[SessionEntry]) -> Result<()> {
    let folder = torrents_dir_for_session(path);
    let missing: Vec<&String> = entries
        .iter()
        .filter_map(|entry| entry.options.get(BT_METADATA_REF_KEY))
        .filter(|sha256| !folder.join(sha256).is_file())
        .collect();
    if missing.is_empty() {
        return Ok(());
    }
    let present = tokio::fs::read(path).await.unwrap_or_default();
    let present = decode_session_content(path, &present).unwrap_or_default();
    if missing.iter().all(|sha256| present.contains(sha256.as_str())) {
        return Ok(());
    }
    Err(Aria2Error::Io(
        "An entry refers to a torrent description that is not beside this session".to_string(),
    ))
}

fn is_gzip_path(path: &Path) -> bool {
    path.extension() == Some(OsStr::new("gz"))
}

fn decode_session_content<'a>(path: &Path, bytes: &'a [u8]) -> Result<Cow<'a, str>> {
    if !is_gzip_path(path) {
        return std::str::from_utf8(bytes).map(Cow::Borrowed).map_err(|e| {
            Aria2Error::Io(format!(
                "Failed to decode session file {}: {}",
                path.display(),
                e
            ))
        });
    }

    let mut decoder = GzDecoder::new(bytes);
    let mut content = String::new();
    decoder.read_to_string(&mut content).map_err(|e| {
        Aria2Error::Io(format!(
            "Failed to decompress session file {}: {}",
            path.display(),
            e
        ))
    })?;
    Ok(Cow::Owned(content))
}

fn encode_session_content(path: &Path, text: &str) -> Result<Vec<u8>> {
    if !is_gzip_path(path) {
        return Ok(text.as_bytes().to_vec());
    }

    let mut encoder = GzEncoder::new(Vec::new(), Compression::default());
    encoder.write_all(text.as_bytes()).map_err(|e| {
        Aria2Error::Io(format!(
            "Failed to compress session file {}: {}",
            path.display(),
            e
        ))
    })?;
    encoder.finish().map_err(|e| {
        Aria2Error::Io(format!(
            "Failed to finish compressed session file {}: {}",
            path.display(),
            e
        ))
    })
}
