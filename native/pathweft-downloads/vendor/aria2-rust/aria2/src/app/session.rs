//! Session management for download persistence
//!
//! This module handles saving and restoring download sessions:
//! - Restoring incomplete downloads from session files
//! - Saving session state on shutdown
//! - Mapping session entries to download options

use super::App;
use aria2_core::config::project_initial_options;
#[cfg(all(feature = "metalink", feature = "bittorrent"))]
use aria2_core::request::request_group::{BtDependency, BtFileMapping, MetadataInfo, RequestGroup};
use aria2_core::request::request_group::{DownloadOptions, GroupId};
use aria2_core::session::active_session::ActiveSessionManager;
use aria2_core::session::bt_metadata_store::{
    BT_CHOICE_KEY, BT_METADATA_DATA_KEY, BT_METADATA_REF_KEY, BT_PRIVATE_KEY,
};
#[cfg(feature = "bittorrent")]
use aria2_core::session::bt_metadata_store::{
    BtMetadata, LoadMetadataOutcome, SavedBtMetadata, load_metadata_from_ref_detailed,
};
#[cfg(all(feature = "metalink", feature = "bittorrent"))]
use aria2_core::session::session_entry::SessionEntry;
use aria2_core::session::session_serializer::load_from_bytes;
use aria2_core::util::rwlock_ext::RwLockRecover;
use std::path::{Path, PathBuf};
#[cfg(all(feature = "metalink", feature = "bittorrent"))]
use std::sync::{Arc, RwLock};
use tracing::{debug, info, warn};

#[cfg(feature = "bittorrent")]
fn decode_bt_session_metadata(encoded: &str) -> std::result::Result<Vec<u8>, String> {
    use base64::Engine;

    let json = base64::engine::general_purpose::STANDARD
        .decode(encoded)
        .map_err(|error| format!("invalid base64 torrent metadata: {error}"))?;
    serde_json::from_slice(&json)
        .map_err(|error| format!("invalid encoded torrent metadata: {error}"))
}

#[cfg(feature = "bittorrent")]
fn resolve_bt_session_metadata(
    session_path: &Path,
    options: &std::collections::HashMap<String, String>,
    gid: u64,
) -> Option<SavedBtMetadata> {
    if let Some(sha) = options.get(BT_METADATA_REF_KEY) {
        return match load_metadata_from_ref_detailed(session_path, sha) {
            LoadMetadataOutcome::Loaded(meta) => Some(SavedBtMetadata::Here(meta)),
            LoadMetadataOutcome::Unavailable => Some(SavedBtMetadata::NotRead {
                sha256: sha.clone(),
                session_path: session_path.to_path_buf(),
            }),
            LoadMetadataOutcome::InvalidRef => None,
        };
    }
    if let Some(encoded) = options.get(BT_METADATA_DATA_KEY) {
        match decode_bt_session_metadata(encoded) {
            Ok(data) => return Some(SavedBtMetadata::Here(BtMetadata::from_bytes(data))),
            Err(error) => warn!(
                gid = %gid,
                error = %error,
                "Ignoring invalid BitTorrent metadata in session entry"
            ),
        }
    }
    None
}

/// Pathweft (#854): what the last run knew. A list saved before this was kept says nothing, and nothing is concluded from its options.
fn known_private(options: &std::collections::HashMap<String, String>) -> bool {
    options
        .get(BT_PRIVATE_KEY)
        .is_some_and(|value| value == "true")
}

/// A build without BitTorrent keeps no description, so its first save would lose those of the session for good.
#[cfg(not(feature = "bittorrent"))]
fn refuse_descriptions(
    entries: &[aria2_core::session::session_entry::SessionEntry],
) -> std::result::Result<(), String> {
    let has_one = entries.iter().any(|entry| {
        [BT_METADATA_DATA_KEY, BT_METADATA_REF_KEY]
            .iter()
            .any(|key| entry.options.contains_key(*key))
    });
    if has_one {
        return Err("the session holds torrents, and this build has no BitTorrent".to_string());
    }
    Ok(())
}

impl App {
    /// Restore incomplete download tasks from a session file.
    ///
    /// This method is called at startup to resume downloads from the
    /// --input-file session file.
    ///
    /// # Restore Logic
    /// 1. Skip entries with status "complete"
    /// 2. Skip entries with both completed_length and total_length as 0
    /// 3. Recreate download tasks for entries with progress
    /// 4. BT download bitfield info is preserved for later use
    ///
    /// # Returns
    /// - `Ok(usize)`: Number of successfully restored tasks
    /// - `Err(String)`: Error during restoration
    pub async fn restore_session(&self) -> std::result::Result<usize, String> {
        let input_file = match self.get_opt_str("input-file").await {
            Some(path) => path,
            None => return Ok(0), // No input-file specified
        };

        let session_path = PathBuf::from(&input_file);
        // Pathweft (#481): only a missing file is a first start. One that cannot be read may hold every download, and the list of an engine
        // that started without them would be saved over it.
        let bytes = match tokio::fs::read(&session_path).await {
            Ok(bytes) if Self::looks_like_session(&bytes) => bytes,
            Ok(_) => return Ok(0),
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => {
                info!(
                    "Session file does not exist, skipping restore: {}",
                    input_file
                );
                return Ok(0);
            }
            Err(e) => return Err(format!("{input_file}: {e}")),
        };

        info!("Restoring download tasks from session file: {}", input_file);

        // It is read once: a second read could find it held by another program and take that for damage.
        let entries = match load_from_bytes(&session_path, &bytes) {
            Ok(entries) => entries,
            Err(e) => {
                warn!("Failed to load session file: {}", e);
                return Ok(0);
            }
        };
        drop(bytes);

        if entries.is_empty() {
            info!("Session file is empty or has no recoverable entries");
            return Ok(0);
        }

        #[cfg(not(feature = "bittorrent"))]
        refuse_descriptions(&entries)?;

        let mut restored_count = 0;
        let entry_count = entries.len();

        // Pathweft DL-20, DL-22: a restored download takes the proxy of this run. Its entry holds the one of its last run, without
        // the password, and the proxy may have been switched on or off since.
        let mut proxy = Vec::new();
        for name in ["all-proxy", "all-proxy-user", "all-proxy-passwd", "no-proxy"] {
            // As text: no-proxy is kept as a list, which get_opt_str does not give.
            let value = self.config.read().await.get_global_option(name).await;
            proxy.push((name, value.map(|value| value.to_string()).filter(|value| !value.is_empty())));
        }

        // One after the other they go again: in an old session each holds its description as text.
        for entry in entries {
            let entry = &entry;
            // Skip completed entries
            if entry.status == "complete" {
                debug!("Skipping completed entry: GID={:x}", entry.gid);
                continue;
            }

            // C++ restores ALL non-finished entries, even those with 0/0 progress
            // (newly added but never started). Only skip entries that have
            // explicitly been marked as "removed" — they should not be restored.
            if entry.status == "removed" {
                debug!("Skipping removed entry: GID={:x}", entry.gid);
                continue;
            }

            // Keep the persisted request options separate from Rust-only
            // session metadata before reconstructing execution settings.
            let mut restored_options = entry.options.clone();
            // A session entry represents interrupted work. Resume from its
            // data/control files even if persisted per-task options disabled
            // continuation or came from an older session without that option.
            restored_options.insert("continue".to_string(), "true".to_string());
            // Pathweft PROG-15: whether it waits is the state the entry was saved in. The option is how it was added; one that was
            // added paused and started since would wait again after every start.
            restored_options.remove("pause");
            if self.wait_for_choice_gids.contains(&GroupId::new(entry.gid)) {
                restored_options.insert("pause-metadata".to_string(), "true".to_string());
                restored_options.remove("select-file");
            }
            for (name, value) in &proxy {
                match value {
                    Some(value) => restored_options.insert((*name).to_string(), value.clone()),
                    None => restored_options.remove(*name),
                };
            }
            let option_snapshot = Self::session_option_snapshot(&restored_options);
            let opts = Self::map_entry_to_download_options(&restored_options);

            #[cfg(all(feature = "metalink", feature = "bittorrent"))]
            if let Some(payload_gid) = standard_graph_payload_gid(entry) {
                match self
                    .restore_standard_metalink_graph(
                        &session_path,
                        entry,
                        payload_gid,
                        opts.clone(),
                        option_snapshot.clone(),
                    )
                    .await
                {
                    Ok(count) => {
                        restored_count += count;
                        continue;
                    }
                    Err(error) => {
                        warn!(
                            gid = %entry.gid,
                            error = %error,
                            "Failed to restore Metalink graph entry; falling back to plain session task"
                        );
                    }
                }
            }

            info!(
                "Restoring download task: GID={:x}, URIs={}, progress={}/{}",
                entry.gid, entry.uris.len(), entry.completed_length, entry.total_length
            );

            // Add group through RequestGroupMan
            {
                let man = &self.request_man;
                let gid = GroupId::new(entry.gid);
                match man.add_group_with_gid(gid, entry.uris.clone(), opts) {
                    Ok(()) => {
                        restored_count += 1;
                        info!("Successfully restored task #{}", gid.value());
                        // Before its files are listed, which need its web seeds.
                        if let Some(group) = man.find_group(gid) {
                            group.recover().restore_carried(&entry.options);
                        }

                        // Pathweft DL-24: a torrent that is paused lists its files after a restart too.
                        #[cfg(feature = "bittorrent")]
                        let resolved_bt_meta =
                            resolve_bt_session_metadata(&session_path, &entry.options, gid.value());
                        #[cfg(feature = "bittorrent")]
                        let wait_for_choice = matches!(resolved_bt_meta, Some(SavedBtMetadata::Here(_)))
                            && man
                                .find_group(gid)
                                .is_some_and(|group| group.recover().options().pause_metadata);
                        #[cfg(not(feature = "bittorrent"))]
                        let wait_for_choice = false;
                        #[cfg(feature = "bittorrent")]
                        if (entry.paused || entry.status == "paused" || wait_for_choice)
                            && !entry.options.contains_key("aria2-rust-file-mappings")
                            && let Some(group) = man.find_group(gid)
                            && let Some(SavedBtMetadata::Here(meta)) = &resolved_bt_meta
                        {
                            let options = group.recover().options().clone();
                            if let Err(error) =
                                aria2_core::engine::bittorrent::download::command::prepare_group_metadata(
                                    group,
                                    meta.as_slice(),
                                    &options,
                                    options.dir.as_deref(),
                                    &[],
                                )
                            {
                                warn!(gid = %gid.value(), %error, "Could not list the files of a paused torrent");
                            }
                        }

                        // Store BT bitfield if present
                        if let Some(group_lock) = man.find_group(gid) {
                            let mut group = group_lock.recover_mut();
                            // Before its options, which it decides about.
                            if known_private(&entry.options) {
                                group.note_private();
                            }
                            group.set_option_snapshot(option_snapshot.clone());
                            // Pathweft PROG-15: a metalink's file that had not begun keeps the name the list gives it.
                            if let Some(name) = entry.options.get("aria2-rust-output-name")
                                && !entry.options.contains_key("out")
                                && !entry.options.contains_key("pathweft-output")
                            {
                                group.set_output_name(name.clone());
                            }
                            if entry.bitfield.is_some() {
                                group.set_bt_bitfield(entry.bitfield.clone());
                                debug!(
                                    "Set BT bitfield for GID={}, bits={}",
                                    gid.value(),
                                    entry.bitfield.as_ref().map(|b| b.len()).unwrap_or(0)
                                );
                            }
                            if let Some(info_hash_hex) = entry.info_hash_hex.clone() {
                                group.set_bt_metadata(
                                    entry.num_pieces.unwrap_or(0),
                                    entry.piece_length.unwrap_or(0),
                                    info_hash_hex,
                                );
                            }
                            #[cfg(feature = "bittorrent")]
                            match resolved_bt_meta {
                                Some(SavedBtMetadata::Here(meta)) => {
                                    group.set_bt_metadata_data(meta);
                                }
                                Some(unread) => group.set_saved_bt_metadata(unread),
                                None => {}
                            }
                            group.update_progress(entry.completed_length);
                            if entry.total_length > 0 || group.total_length() == 0 {
                                group.set_total_length(entry.total_length);
                            }
                        }
                        if (entry.paused || entry.status == "paused" || wait_for_choice)
                            && let Err(error) = self.request_man.pause_group(gid)
                        {
                            warn!(gid = %gid.value(), error = %error, "Failed to restore paused task state");
                        }
                    }
                    Err(e) => {
                        warn!("Failed to restore task (GID={:x}): {}", entry.gid, e);
                    }
                }
            }
        }

        info!(
            "Session restore complete: {} entries total, {} tasks restored",
            entry_count,
            restored_count
        );
        Ok(restored_count)
    }

    #[cfg(all(feature = "metalink", feature = "bittorrent"))]
    async fn restore_standard_metalink_graph(
        &self,
        session_path: &Path,
        entry: &SessionEntry,
        payload_gid: GroupId,
        mut payload_options: DownloadOptions,
        mut option_snapshot: std::collections::HashMap<String, serde_json::Value>,
    ) -> std::result::Result<usize, String> {
        let metadata_gid = GroupId::new(entry.gid);
        if metadata_gid == payload_gid {
            return Err("metadata and payload GIDs must differ".to_string());
        }
        let metadata_uri = entry
            .options
            .get("aria2-rust-metadata-uri")
            .cloned()
            .or_else(|| entry.uris.first().cloned())
            .filter(|uri| !uri.is_empty())
            .ok_or_else(|| "Metalink graph entry has no metadata URI".to_string())?;

        let metadata_path = entry
            .options
            .get("aria2-rust-metadata-path")
            .cloned()
            .map(PathBuf::from)
            .unwrap_or_else(|| {
                let name = metadata_uri
                    .rsplit('/')
                    .next()
                    .filter(|name| !name.is_empty())
                    .unwrap_or("metadata.torrent");
                PathBuf::from(payload_options.dir.as_deref().unwrap_or(".")).join(name)
            });
        let output_name = entry
            .options
            .get("aria2-rust-output-name")
            .cloned()
            .or_else(|| payload_options.out.clone())
            .ok_or_else(|| "Metalink graph entry has no payload output name".to_string())?;
        let payload_path =
            PathBuf::from(payload_options.dir.as_deref().unwrap_or(".")).join(&output_name);
        let metadata_info = MetadataInfo::new(metadata_gid, &metadata_uri)
            .with_metadata_path(metadata_path.to_string_lossy());

        let fallback_uris =
            decode_session_uris(entry.options.get("aria2-rust-fallback-uris")).unwrap_or_default();
        let file_mappings = decode_session_mappings(entry.options.get("aria2-rust-file-mappings"))
            .unwrap_or_default();
        let chosen_in_torrent = entry.options.contains_key(BT_CHOICE_KEY);
        if !file_mappings.is_empty() && !chosen_in_torrent {
            // These are the numbers of the list.
            payload_options.select_file = None;
            option_snapshot.remove("select-file");
        }
        let saved_metadata =
            resolve_bt_session_metadata(session_path, &entry.options, entry.gid);
        let memory_source = entry
            .options
            .get("aria2-rust-metadata-memory")
            .is_some_and(|value| value == "true")
            // The session keeps the description itself, so no file of it is needed.
            || saved_metadata.is_some();

        let mut metadata_options = payload_options.clone();
        metadata_options.follow_torrent =
            Some(aria2_core::request::request_group::FollowMode::Disabled);
        metadata_options.follow_metalink =
            Some(aria2_core::request::request_group::FollowMode::Disabled);
        metadata_options.dir = metadata_path
            .parent()
            .map(|parent| parent.to_string_lossy().into_owned());
        metadata_options.out = metadata_path
            .file_name()
            .map(|name| name.to_string_lossy().into_owned());
        let metadata = Arc::new(RwLock::new(RequestGroup::new(
            metadata_gid,
            vec![metadata_uri.clone()],
            metadata_options,
        )));
        metadata
            .recover_mut()
            .set_option_snapshot(option_snapshot.clone());
        if memory_source {
            metadata.recover().mark_in_memory_download();
            match &saved_metadata {
                Some(SavedBtMetadata::Here(meta)) => {
                    metadata.recover().set_in_memory_data(meta.bytes());
                }
                // It tries the file again before it goes online.
                Some(unread) => metadata.recover().set_saved_bt_metadata(unread.clone()),
                None => {}
            }
        }
        metadata.recover().set_belongs_to_gid(payload_gid);

        let payload = Arc::new(RwLock::new(RequestGroup::new(
            payload_gid,
            vec![format!("bt://{}", metadata_gid.to_hex_string())],
            payload_options,
        )));
        if known_private(&entry.options) {
            payload.recover().note_private();
        }
        payload.recover().restore_carried(&entry.options);
        payload.recover_mut().set_option_snapshot(option_snapshot);
        payload.recover().set_output_name(output_name);
        payload.recover().set_metadata_info(metadata_info.clone());
        // The payload is what a save writes, and it takes the description in only when the metadata download has ended.
        if let Some(saved) = saved_metadata {
            payload.recover().set_saved_bt_metadata(saved);
        }
        if let Some(bitfield) = entry.bitfield.clone() {
            payload.recover().set_bt_bitfield(Some(bitfield));
        }
        if let (Some(num_pieces), Some(piece_length), Some(info_hash_hex)) = (
            entry.num_pieces,
            entry.piece_length,
            entry.info_hash_hex.clone(),
        ) {
            payload
                .recover()
                .set_bt_metadata(num_pieces, piece_length, info_hash_hex);
        }
        let dependency = if memory_source {
            BtDependency::new_memory_with_fallback(
                metadata_gid,
                Arc::clone(&payload),
                Arc::clone(&metadata),
                payload_path,
                metadata_info,
                fallback_uris,
            )
        } else {
            BtDependency::new_file_with_fallback(
                metadata_gid,
                Arc::clone(&payload),
                metadata_path,
                payload_path,
                metadata_info,
                fallback_uris,
            )
        }
        .with_file_mappings(file_mappings)
        .with_choice_in_torrent(chosen_in_torrent);
        payload.recover().set_dependency(Box::new(dependency));
        payload.recover().set_total_length(entry.total_length);
        payload
            .recover()
            .set_completed_length(entry.completed_length);
        if entry.paused || entry.status == "paused" {
            metadata
                .recover_mut()
                .pause()
                .map_err(|error| error.to_string())?;
            payload
                .recover_mut()
                .pause()
                .map_err(|error| error.to_string())?;
        }

        let manager = &self.request_man;
        if manager.find_group(metadata_gid).is_some() || manager.find_group(payload_gid).is_some() {
            return Err("Metalink graph GID already exists".to_string());
        }
        manager.add_group_arc(metadata);
        manager.add_group_arc(payload);
        Ok(2)
    }

    /// Save active session on application shutdown.
    ///
    /// Called after engine finishes to save all incomplete downloads
    /// to the session file.
    ///
    /// # Returns
    /// - `Ok(Option<usize>)`: Number of saved entries (if save-session is configured)
    /// - `Err(String)`: Error during save
    pub async fn save_session_on_shutdown(&self) -> std::result::Result<Option<usize>, String> {
        let save_path = match self.get_opt_str("save-session").await {
            Some(path) => path,
            None => {
                debug!("save-session not configured, skipping shutdown save");
                return Ok(None);
            }
        };

        info!("Saving session to: {}", save_path);

        let session_path = PathBuf::from(&save_path);
        let mgr = ActiveSessionManager::new(session_path);

        match mgr.save_session_of(&self.request_man).await {
            Ok(n) => {
                info!("Successfully saved {} entries to {}", n, save_path);
                Ok(Some(n))
            }
            Err(e) => {
                warn!("Failed to save session: {}", e);
                Err(e)
            }
        }
    }

    /// Map SessionEntry options HashMap to DownloadOptions
    pub(super) fn map_entry_to_download_options(
        options: &std::collections::HashMap<String, String>,
    ) -> DownloadOptions {
        DownloadOptions::from_option_strings(options)
    }

    fn session_option_snapshot(
        options: &std::collections::HashMap<String, String>,
    ) -> std::collections::HashMap<String, serde_json::Value> {
        project_initial_options(
            options
                .iter()
                .map(|(name, value)| (name.clone(), serde_json::Value::String(value.clone()))),
        )
    }
}

#[cfg(all(feature = "metalink", feature = "bittorrent"))]
fn standard_graph_payload_gid(entry: &SessionEntry) -> Option<GroupId> {
    entry
        .options
        .get("aria2-rust-payload-gid")
        .and_then(|value| GroupId::from_hex_string(value))
}

#[cfg(all(feature = "metalink", feature = "bittorrent"))]
fn decode_session_bytes(value: Option<&String>) -> Option<Vec<u8>> {
    use base64::Engine;

    let value = value?;
    base64::engine::general_purpose::STANDARD.decode(value).ok()
}

#[cfg(all(feature = "metalink", feature = "bittorrent"))]
fn decode_session_uris(value: Option<&String>) -> Option<Vec<String>> {
    let bytes = decode_session_bytes(value)?;
    serde_json::from_slice(&bytes).ok()
}

#[cfg(all(feature = "metalink", feature = "bittorrent"))]
fn decode_session_mappings(value: Option<&String>) -> Option<Vec<BtFileMapping>> {
    let bytes = decode_session_bytes(value)?;
    serde_json::from_slice(&bytes).ok()
}

#[cfg(all(test, not(feature = "bittorrent")))]
mod tests {
    use super::*;
    use aria2_core::config::OptionValue;

    #[tokio::test]
    async fn a_session_with_torrents_is_refused_and_a_plain_one_is_not() {
        let dir = tempfile::TempDir::new().unwrap();
        let session = dir.path().join("session.txt");
        let app = App::new();
        app.config
            .write()
            .await
            .set_global_option(
                "input-file",
                OptionValue::Str(session.to_string_lossy().into_owned()),
            )
            .await
            .unwrap();
        let plain = "https://example.test/plain.bin\n GID=0000000000000001\n\n";
        for key in [BT_METADATA_DATA_KEY, BT_METADATA_REF_KEY] {
            let torrent = format!("bt://0000000000000002\n GID=0000000000000002\n {key}=00\n");
            std::fs::write(&session, format!("{plain}{torrent}")).unwrap();
            assert!(app.restore_session().await.is_err(), "{key}");
            assert!(app.request_man.list_groups().is_empty(), "{key}");
        }
        std::fs::write(&session, plain).unwrap();
        assert_eq!(app.restore_session().await, Ok(1));
    }
}
