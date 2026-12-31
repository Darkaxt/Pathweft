//! Serialization logic for converting RequestGroups to session file format

use std::collections::{HashMap, HashSet};
use std::path::Path;
use std::sync::Arc;

use crate::error::{Aria2Error, Result};
use crate::request::request_group::{
    DownloadOptions, DownloadResult, DownloadResultCode, DownloadStatus, RequestGroup,
};
use crate::session::bt_metadata_store::{
    BT_CHOICE_KEY, BT_METADATA_REF_KEY, BT_PRIVATE_KEY, BtMetadata, SavedBtMetadata,
    load_metadata_from_ref, torrents_dir_for_session, write_metadata_file,
};
use crate::util::rwlock_ext::RwLockRecover;

use super::SessionEntry;
use super::file_io::same_session;
use super::download_options_to_map_with_snapshot;

/// Converts a RequestGroup to a SessionEntry for serialization
///
/// Extracts relevant information from a RequestGroup (including progress,
/// status, BT-specific fields) and creates a SessionEntry suitable for
/// serialization to a session file.
///
/// # Arguments
///
/// * `group` - Reference to the RequestGroup to convert
///
/// # Returns
///
/// Some(SessionEntry) if the group should be serialized (active/waiting/paused),
/// None if the group is complete/removed/error (should not persist)
///
/// # Note
///
/// This function extracts information from synchronous fields and methods on the RequestGroup.
pub fn group_to_entry(group: &RequestGroup) -> Option<SessionEntry> {
    group_to_entry_parts(group).map(whole_entry)
}

/// The entry with its description inside; of one that could not be read it keeps the reference.
fn whole_entry((mut entry, saved): SessionPart) -> SessionEntry {
    match saved {
        Some(SavedBtMetadata::Here(meta)) => insert_description(&mut entry, &meta),
        Some(SavedBtMetadata::NotRead { sha256, .. }) => {
            entry.options.insert(BT_METADATA_REF_KEY.to_string(), sha256);
        }
        None => {}
    }
    entry
}

/// Writes the description into the entry itself.
fn insert_description(entry: &mut SessionEntry, meta: &BtMetadata) {
    #[cfg(feature = "bittorrent")]
    if let Ok(encoded) = encode_descriptor(&meta.as_slice()) {
        entry.options.insert(
            crate::session::bt_metadata_store::BT_METADATA_DATA_KEY.to_string(),
            encoded,
        );
    }
    #[cfg(not(feature = "bittorrent"))]
    let _ = (entry, meta);
}

#[cfg(feature = "bittorrent")]
fn encode_magnet_param(input: &str) -> String {
    let mut out = String::with_capacity(input.len());
    for byte in input.bytes() {
        if byte.is_ascii_alphanumeric() || matches!(byte, b'-' | b'_' | b'.' | b'~') {
            out.push(byte as char);
        } else {
            use std::fmt::Write;
            let _ = write!(out, "%{byte:02X}");
        }
    }
    out
}

/// Build a recovery magnet URI carrying the torrent's hash, own tracker tiers,
/// web seeds, and private flag so a followed torrent whose description file is
/// missing or unreadable can still be identified and resumed (#864).
#[cfg(feature = "bittorrent")]
fn build_recovery_magnet(
    info_hash_hex: &str,
    trackers: &[Vec<String>],
    web_seeds: &[String],
    private: bool,
) -> String {
    let mut magnet = format!("magnet:?xt=urn:btih:{info_hash_hex}");
    for tier in trackers {
        for tr in tier {
            magnet.push_str("&tr=");
            magnet.push_str(&encode_magnet_param(tr));
        }
    }
    for seed in web_seeds {
        magnet.push_str("&ws=");
        magnet.push_str(&encode_magnet_param(
            &crate::session::session_entry::strip_uri_userinfo(seed),
        ));
    }
    if private {
        magnet.push_str("&x.private=1");
    }
    magnet
}

/// What a session keeps of the options of a download, whether it is saved while it runs or after it stopped.
pub(crate) fn options_to_map(group: &RequestGroup) -> HashMap<String, String> {
    let (typed, snapshot) = group.options_to_save();
    let mut options = download_options_to_map_with_snapshot(&typed, snapshot.as_ref());
    if group.is_private_torrent() {
        options.insert(BT_PRIVATE_KEY.to_string(), "true".to_string());
    }
    if let Some(output_name) = group.output_name() {
        options.insert("aria2-rust-output-name".to_string(), output_name);
    }
    // Pathweft PROG-15: restored, a metalink's file is a plain download; its checksum goes on with it.
    if let Some(checksum) = group.metalink_checksum.recover().clone() {
        options.entry("checksum".to_string()).or_insert(checksum);
    }
    group.save_carried(&mut options);
    options
}

fn group_to_entry_parts(group: &RequestGroup) -> Option<SessionPart> {
    // aria2 does not persist generated child groups. They are recreated by
    // the parent metadata handler after restart, so persisting them would
    // duplicate work and break the parent-child lifecycle.
    if group.belongs_to_gid().is_some() {
        return None;
    }

    let status = group.status();

    match status {
        DownloadStatus::Complete | DownloadStatus::Removed | DownloadStatus::Error(_) => None,
        _ => {
            let mut gid = group.gid().value();
            #[cfg(feature = "bittorrent")]
            let saved = group.bt_metadata_to_save();
            #[cfg(not(feature = "bittorrent"))]
            let saved: Option<SavedBtMetadata> = None;
            // aria2 writes remaining URIs first and spent URIs second, while
            // suppressing duplicates. The RequestGroup's initial URI list is
            // stale once a DownloadContext has dispatched a request.
            // Pathweft: not that of a torrent. Its addresses hang on its files, and only on the chosen ones here, so without its own
            // address first it could have none and be left out of the session.
            let own_uris = if saved.is_some() { group.uris() } else { &[] };
            let mut seen_uris = HashSet::new();
            let mut uris = own_uris
                .iter()
                .map(|uri| uri.to_string())
                .chain(group.get_remaining_uris())
                .chain(group.get_spent_uris())
                .filter(|uri| seen_uris.insert(uri.clone()))
                .collect::<Vec<_>>();

            if uris.is_empty() {
                return None;
            }

            let mut options = options_to_map(group);

            #[cfg(feature = "bittorrent")]
            let bt_dependency = group.bt_dependency_descriptor();

            // C++ SessionSerializer persists the metadata URI/GID for a
            // generated download, not the synthetic payload URI. Preserve
            // that wire-compatible identity and carry the Rust graph details
            // in namespaced options that older aria2 versions ignore.
            if let Some(info) = graph_metadata_info(
                group.metadata_info(),
                #[cfg(feature = "bittorrent")]
                bt_dependency.is_some(),
            ) && let Some(metadata_gid) = info.gid()
                && !info.uri().is_empty()
            {
                options.insert(
                    "aria2-rust-payload-gid".to_string(),
                    group.gid().to_hex_string(),
                );
                options.insert(
                    "aria2-rust-metadata-uri".to_string(),
                    crate::session::session_entry::strip_uri_userinfo(info.uri()),
                );
                if let Some(path) = info.metadata_path() {
                    options.insert("aria2-rust-metadata-path".to_string(), path.to_string());
                }
                gid = metadata_gid.value();
                uris = vec![info.uri().to_string()];
            }

            #[cfg(feature = "bittorrent")]
            if let Some((memory_source, fallback_uris, file_mappings)) = bt_dependency {
                options.insert(
                    "aria2-rust-metadata-memory".to_string(),
                    memory_source.to_string(),
                );
                let stripped_fallbacks: Vec<String> = fallback_uris
                    .iter()
                    .map(|u| crate::session::session_entry::strip_uri_userinfo(u))
                    .collect();
                if let Ok(encoded) = encode_descriptor(&stripped_fallbacks) {
                    options.insert("aria2-rust-fallback-uris".to_string(), encoded);
                }
                if let Ok(encoded) = encode_descriptor(&file_mappings) {
                    options.insert("aria2-rust-file-mappings".to_string(), encoded);
                }
                if group.bt_choice_in_torrent() {
                    options.insert(BT_CHOICE_KEY.to_string(), "true".to_string());
                }
            }

            // Pathweft DL-26: stopped only to start again with new options, it goes on after a restart too.
            let restarts = status.is_paused() && group.is_restart_requested();
            let paused = status.is_paused() && !restarts;

            // Extract progress information using new atomic fields (lock-free)
            let total_length = group.get_total_length_atomic();
            let completed_length = group.get_completed_length();
            let upload_length = group.get_uploaded_length();
            let download_speed = group.get_download_speed_cached();

            // Convert DownloadStatus to string representation
            let status_str = match status {
                DownloadStatus::Active => "active",
                _ if restarts => "waiting",
                DownloadStatus::Waiting => "waiting",
                DownloadStatus::Paused => "paused",
                DownloadStatus::Complete | DownloadStatus::Removed => "complete",
                DownloadStatus::Error(_) => "error",
            }
            .to_string();

            // Extract error code if in error state
            let error_code = match &status {
                DownloadStatus::Error(_) => Some(1), // Generic error code
                _ => None,
            };

            // Get BT bitfield if available
            let bitfield = group.get_bt_bitfield();

            // Get BT metadata fields (Task 5: session persistence enhancement)
            let num_pieces = group.get_bt_num_pieces();
            let piece_length = group.get_bt_piece_length();
            let info_hash_hex = group
                .info_hash_hex()
                .or_else(|| group.get_bt_info_hash_hex());
            #[cfg(feature = "bittorrent")]
            if let Some(ref hash) = info_hash_hex
                && !uris.iter().any(|u| u.starts_with("magnet:"))
            {
                let trackers = group.own_trackers();
                let magnet = build_recovery_magnet(
                    hash,
                    &trackers,
                    &group.web_seeds(),
                    group.is_private_torrent(),
                );
                uris.push(magnet);
            }

            Some((SessionEntry {
                gid,
                uris,
                options,
                paused,

                // Progress fields (from atomic fields for performance)
                total_length,
                completed_length,
                upload_length,
                download_speed,
                status: status_str,
                error_code,

                // BT-specific fields (from RequestGroup)
                bitfield,
                num_pieces: if num_pieces > 0 {
                    Some(num_pieces)
                } else {
                    None
                },
                piece_length: if piece_length > 0 {
                    Some(piece_length)
                } else {
                    None
                },
                info_hash_hex,

                // Resume offset (use completed_length as reasonable default)
                resume_offset: if completed_length > 0 {
                    Some(completed_length)
                } else {
                    None
                },
            }, saved))
        }
    }
}

/// Converts a stopped `DownloadResult` into a resumable session entry.
///
/// aria2_original writes terminal results only when `force-save` is enabled
/// (or when the result is an in-progress/error result allowed by the save
/// policy). A terminal result is written as a waiting session task so the
/// restore path does not discard it as already complete or removed.
pub fn download_result_to_entry(result: &DownloadResult) -> Option<SessionEntry> {
    download_result_to_entry_parts(result).map(whole_entry)
}

fn download_result_to_entry_parts(result: &DownloadResult) -> Option<SessionPart> {
    if result.belongs_to.is_some() {
        return None;
    }

    let mut seen_uris = HashSet::new();
    let mut uris = Vec::new();
    #[cfg(feature = "bittorrent")]
    for uri in result.torrent_uris() {
        if seen_uris.insert(uri.clone()) {
            uris.push(uri.clone());
        }
    }
    for file in &result.files {
        for uri in file.uris.iter().filter(|uri| uri.status == "waiting") {
            if seen_uris.insert(uri.uri.clone()) {
                uris.push(uri.uri.clone());
            }
        }
        for uri in file.uris.iter().filter(|uri| uri.status != "waiting") {
            if seen_uris.insert(uri.uri.clone()) {
                uris.push(uri.uri.clone());
            }
        }
    }
    if uris.is_empty() {
        return None;
    }

    let mut options = if let Some(snapshot) = result.option_snapshot() {
        let values = snapshot
            .iter()
            .filter_map(|(key, value)| {
                crate::request::request_group::option_value_to_string(value)
                    .map(|value| (key.clone(), value))
            })
            .collect::<std::collections::HashMap<_, _>>();
        let mut map = download_options_to_map_with_snapshot(
            &DownloadOptions::from_option_strings(&values),
            Some(snapshot),
        );
        if let Some(extra) = result.options_without_snapshot() {
            for (k, v) in extra {
                map.entry(k.clone()).or_insert_with(|| v.clone());
            }
        }
        map
    } else {
        result.options_without_snapshot().cloned().unwrap_or_default()
    };
    if result.attrs.contains_key("pathweftPrivate") {
        options.insert(BT_PRIVATE_KEY.to_string(), "true".to_string());
    }
    if let Some(name) = result.output_name()
        && !options.contains_key("out")
        && !options.contains_key("pathweft-output")
    {
        options.insert("aria2-rust-output-name".to_string(), name.to_string());
    }

    #[cfg(feature = "bittorrent")]
    if !result.info_hash.is_empty() && !uris.iter().any(|u| u.starts_with("magnet:")) {
        let magnet = build_recovery_magnet(
            &result.info_hash,
            &result.own_trackers,
            result.web_seeds(),
            result.attrs.contains_key("pathweftPrivate"),
        );
        uris.push(magnet);
    }

    #[cfg(feature = "bittorrent")]
    let saved = result.bt_metadata_to_save().cloned();
    #[cfg(not(feature = "bittorrent"))]
    let saved: Option<SavedBtMetadata> = None;

    let bitfield = if result.bitfield.is_empty() {
        None
    } else {
        super::decode_hex(&result.bitfield).ok()
    };

    Some((SessionEntry {
        gid: result.gid.value(),
        uris,
        options,
        paused: false,
        total_length: result.total_length,
        completed_length: result.completed_length,
        upload_length: result.upload_length,
        download_speed: result.download_speed,
        status: "waiting".to_string(),
        error_code: (result.code != DownloadResultCode::Finished)
            .then(|| result.code.as_code() as i32),
        bitfield,
        num_pieces: (result.num_pieces > 0).then_some(result.num_pieces),
        piece_length: (result.piece_length > 0).then_some(result.piece_length),
        info_hash_hex: (!result.info_hash.is_empty()).then(|| result.info_hash.clone()),
        resume_offset: (result.completed_length > 0).then_some(result.completed_length),
    }, saved))
}

pub(crate) fn should_save_download_result(result: &DownloadResult) -> bool {
    result.should_save_in_session()
}

fn graph_metadata_info(
    info: Option<crate::request::request_group::MetadataInfo>,
    #[cfg(feature = "bittorrent")] has_bt_dependency: bool,
) -> Option<crate::request::request_group::MetadataInfo> {
    #[cfg(feature = "bittorrent")]
    if !has_bt_dependency {
        return None;
    }

    info
}

#[cfg(feature = "bittorrent")]
fn encode_descriptor<T: serde::Serialize>(value: &T) -> std::result::Result<String, String> {
    use base64::Engine;

    let json = serde_json::to_vec(value).map_err(|error| error.to_string())?;
    Ok(base64::engine::general_purpose::STANDARD.encode(json))
}

/// Serializes multiple RequestGroups to session file format
///
/// Converts each active/waiting/paused RequestGroup into a SessionEntry
/// and serializes them all into a single string suitable for writing to
/// a session file.
///
/// # Arguments
///
/// * `groups` - Slice of `Arc<std::sync::RwLock<RequestGroup>>` references
///
/// # Returns
///
/// Result containing the serialized string or an error
///
/// # Filtering
///
/// Only groups with non-empty URIs and non-terminal statuses are included.
/// Complete, removed, error, and generated child groups are skipped. Parent
/// groups remain eligible so their persisted GID can be used to recreate the
/// metadata workflow after restart.
///
/// # Example
///
/// ```rust,no_run
/// use aria2_core::session::session_serializer::serialize_groups;
/// use std::sync::Arc;
/// use std::sync::RwLock;
///
/// #[tokio::main]
/// async fn main() {
///     let groups: Vec<Arc<RwLock<aria2_core::request::request_group::RequestGroup>>> = vec![];
///     let _content = serialize_groups(&groups).unwrap();
/// }
/// ```
pub fn serialize_groups(groups: &[Arc<std::sync::RwLock<RequestGroup>>]) -> Result<String> {
    serialize_groups_with_results(groups, &[])
}

/// Serializes active/reserved groups and eligible stopped results.
pub fn serialize_groups_with_results(
    groups: &[Arc<std::sync::RwLock<RequestGroup>>],
    results: &[DownloadResult],
) -> Result<String> {
    let mut output = String::new();

    for group_lock in groups {
        let group = group_lock.recover();
        if let Some(entry) = group_to_entry(&group) {
            output.push_str(&entry.serialize());
            output.push('\n');
        }
    }

    for result in results {
        if should_save_download_result(result)
            && let Some(entry) = download_result_to_entry(result)
        {
            output.push_str(&entry.serialize());
            output.push('\n');
        }
    }

    Ok(output)
}

/// An entry and what is kept of its description.
pub(crate) type SessionPart = (SessionEntry, Option<SavedBtMetadata>);

/// The entries of a save, without their descriptions copied.
pub(crate) fn group_parts(groups: &[Arc<std::sync::RwLock<RequestGroup>>]) -> Vec<SessionPart> {
    groups
        .iter()
        .filter_map(|group| group_to_entry_parts(&group.recover()))
        .collect()
}

/// The entries of the stopped results that a save keeps.
pub(crate) fn result_parts(results: &[DownloadResult]) -> Vec<SessionPart> {
    results
        .iter()
        .filter(|result| should_save_download_result(result))
        .filter_map(download_result_to_entry_parts)
        .collect()
}

/// Serializes the entries of a save, writing BitTorrent metadata
/// blobs to `<session>-torrents/<sha256>` sidecar files outside any group lock.
///
/// If a sidecar file cannot be written, that entry falls back to the inline
/// `aria2-rust-bt-metadata-data` option so nothing is lost. A description that
/// was not read and belongs to another session is read from there; when that
/// is not possible the save fails, as its reference would point to nothing.
pub(crate) fn serialize_parts_to_sidecar(
    session_path: &Path,
    parts: Vec<SessionPart>,
) -> Result<(String, HashSet<String>)> {
    let torrents_dir = torrents_dir_for_session(session_path);
    let mut write_cache: HashMap<String, bool> = HashMap::new();
    let mut referenced: HashSet<String> = HashSet::new();
    let mut output = String::new();

    for (mut entry, saved) in parts {
        let description = match saved {
            Some(SavedBtMetadata::NotRead {
                sha256,
                session_path: source,
            }) => {
                if same_session(&source, session_path)
                    || referenced.contains(&sha256)
                    || load_metadata_from_ref(session_path, &sha256).is_some()
                {
                    entry
                        .options
                        .insert(BT_METADATA_REF_KEY.to_string(), sha256.clone());
                    referenced.insert(sha256);
                    None
                } else {
                    Some(load_metadata_from_ref(&source, &sha256).ok_or_else(|| {
                        Aria2Error::Io(
                            "A torrent description of another session cannot be read, so this session is not saved"
                                .to_string(),
                        )
                    })?)
                }
            }
            Some(SavedBtMetadata::Here(meta)) => Some(meta),
            None => None,
        };
        if let Some(meta) = description {
            let sha = meta.sha256().to_string();
            let written = *write_cache
                .entry(sha.clone())
                .or_insert_with(|| write_metadata_file(&torrents_dir, &meta).is_ok());
            if written {
                entry.options.insert(BT_METADATA_REF_KEY.to_string(), sha.clone());
                referenced.insert(sha);
            } else {
                insert_description(&mut entry, &meta);
            }
        }
        output.push_str(&entry.serialize());
        output.push('\n');
    }

    Ok((output, referenced))
}
